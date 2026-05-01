using System;
using System.Collections.Generic;
using System.Linq;
using ScheduleSystem.Data;
using ScheduleSystem.Models;

namespace ScheduleSystem.Logic
{
    public class DeepScheduleOptimizer
    {
        private readonly GeneratorSettings _settings;
        private List<string> _errors = new List<string>();
        private const int MAX_PAIRS = 6;

        // Кэши данных
        private List<RoomInfo> _rooms;
        private Dictionary<int, TeacherProfile> _teachersCache = new Dictionary<int, TeacherProfile>();
        private Dictionary<string, GroupProfile> _groupsCache = new Dictionary<string, GroupProfile>();

        // Основная структура расписания для поиска: [RoomID][Week, Day, Pair]
        private Dictionary<int, bool[,,]> _roomSchedule = new Dictionary<int, bool[,,]>();

        // Список уже поставленных занятий (для самопроверки)
        private List<PlacedLesson> _placedLessons = new List<PlacedLesson>();

        public List<string> Errors => _errors;

        public DeepScheduleOptimizer(GeneratorSettings settings)
        {
            _settings = settings;
        }

        public List<ScheduleItem> Generate(List<AcademicPlanItem> planItems, List<RoomInfo> rooms)
        {
            _errors.Clear();
            _placedLessons.Clear();
            _rooms = rooms;

            InitializeData();

            // 1. ПОДГОТОВКА (UNROLLING) ПО МЕТОДИКЕ
            var queue = PrepareQueue(planItems);

            // 2. СОРТИРОВКА ОЧЕРЕДИ
            // Сначала ставим Абсолютных (4) и Лекции
            queue = queue.OrderByDescending(t => t.PriorityScore).ToList();

            // 3. ЖАДНАЯ РАССТАНОВКА
            foreach (var lesson in queue)
            {
                var bestSlot = FindBestSlot(lesson);
                if (bestSlot != null)
                {
                    ApplySlot(lesson, bestSlot);
                }
                else
                {
                    _errors.Add($"Не влезает: {lesson.SubjectName} ({lesson.TeacherName}) для {lesson.GroupName}");
                }
            }

            // 4. САМОПРОВЕРКА И ОПТИМИЗАЦИЯ (SMART SWAP)
            RunSelfOptimization();

            // 5. КОНВЕРТАЦИЯ В РЕЗУЛЬТАТ
            return ConvertToResult();
        }

        // --- ЛОГИКА 1: ПОДГОТОВКА ПО ЧАСАМ ---
        private List<LessonTask> PrepareQueue(List<AcademicPlanItem> plan)
        {
            var tasks = new List<LessonTask>();

            foreach (var item in plan)
            {
                // Лекции
                ProcessHours(tasks, item, LessonType.Lecture, item.LectureInWeek, item.TeacherLecture);
                // Практики
                ProcessHours(tasks, item, LessonType.Practice, item.PracticeInWeek, item.TeacherPractice);
                // Лабы
                ProcessHours(tasks, item, LessonType.Lab, item.LabsInWeek, item.TeacherPractice);
            }
            return tasks;
        }

        private void ProcessHours(List<LessonTask> tasks, AcademicPlanItem item, LessonType type, int hours, string teacherName)
        {
            if (hours <= 0) return;

            int tId = GetTeacherId(teacherName);
            int absolutePriority = 0;
            if (_teachersCache.ContainsKey(tId))
            {
                // Проверяем, есть ли у препода хоть одна комната с приоритетом 4
                if (_teachersCache[tId].RoomPriorities.Values.Any(p => p == 4))
                    absolutePriority = 1;
            }

            // === ЛОГИКА ИЗ ТАБЛИЦЫ ===
            // 1 час = 0.5 пары (мигалка)
            // 2 часа = 1 пара (всегда)
            // 3 часа = 1.5 пары (1 всегда + 1 мигалка)
            // 4 часа = 2 пары (2 всегда) и т.д.

            int fullPairs = hours / 2;
            bool hasHalf = (hours % 2) != 0;

            for (int i = 0; i < fullPairs; i++)
                tasks.Add(new LessonTask(item, type, 0, teacherName, tId, absolutePriority));

            if (hasHalf)
                tasks.Add(new LessonTask(item, type, 1, teacherName, tId, absolutePriority)); // По умолчанию Числитель (1)
        }

        // --- ЛОГИКА 2: УМНЫЙ ПОИСК СЛОТА ---
        private ScheduleSlot FindBestSlot(LessonTask lesson)
        {
            ScheduleSlot bestSlot = null;
            long maxScore = long.MinValue; // long, чтобы большие веса не переполнились

            int endDay = _settings.UseSaturday ? 6 : 5;

            // Перебор всех слотов
            for (int day = 0; day < endDay; day++)
            {
                for (int pair = 1; pair <= MAX_PAIRS; pair++)
                {
                    // HARD CONSTRAINTS (Жесткие ограничения)
                    if (!_teachersCache[lesson.TeacherID].IsAvailable(day, pair)) continue;
                    if (_teachersCache[lesson.TeacherID].IsBusy(lesson.WeekType, day, pair)) continue;
                    if (IsGroupBusy(lesson.GroupName, lesson.WeekType, day, pair)) continue;

                    foreach (var room in _rooms)
                    {
                        if (lesson.RequiresComputers && !room.HasComputers) continue;
                        if (IsRoomBusy(room.RoomID, lesson.WeekType, day, pair)) continue;

                        long score = CalculateScore(lesson, day, pair, room);

                        if (score > maxScore)
                        {
                            maxScore = score;
                            bestSlot = new ScheduleSlot { Day = day, Pair = pair, RoomNumber = room.Number, RoomID = room.RoomID, WeekType = lesson.WeekType };
                        }
                    }
                }
            }
            return bestSlot;
        }

        private long CalculateScore(LessonTask lesson, int day, int pair, RoomInfo room)
        {
            long score = 0;
            var teacher = _teachersCache[lesson.TeacherID];

            // 1. ПРИОРИТЕТ АУДИТОРИИ (ГЛАВНОЕ)
            int priority = 0;
            if (teacher.RoomPriorities.ContainsKey(room.RoomID)) priority = teacher.RoomPriorities[room.RoomID];

            // Магия весов: Приоритет 4 должен перебивать ВСЁ.
            // 4 -> 1,000,000 очков
            // 3 -> 10,000 очков
            if (priority == 4) score += 1000000;
            else if (priority > 0) score += priority * _settings.RoomPriorityWeight * 100;

            // 2. ОКНА (ШТРАФЫ)
            // Если приоритет 4, штрафы фактически игнорируются (миллион минус 100 все равно много)
            bool hasWindow = !HasAdjacentPairs(teacher, day, pair);
            if (hasWindow) score -= _settings.TeacherWindowPenalty * 10;

            // 3. ПОЗДНИЕ ПАРЫ
            if (pair >= 5) score -= _settings.LatePairPenalty * 10;

            return score;
        }

        // --- ЛОГИКА 3: САМОПРОВЕРКА И ОПТИМИЗАЦИЯ (SWAP) ---
        private void RunSelfOptimization()
        {
            // Проходимся N раз, пытаясь улучшить
            for (int cycle = 0; cycle < 2; cycle++)
            {
                bool improved = false;

                // Ищем "обиженных" преподавателей с Абсолютным приоритетом,
                // которые стоят НЕ в своей любимой аудитории
                var unhappyVIPs = _placedLessons
                    .Where(x => x.Task.HasAbsolutePriority && !IsRoomPriority4(x.Task.TeacherID, x.RoomID))
                    .ToList();

                foreach (var victim in unhappyVIPs)
                {
                    // Пытаемся найти их любимую аудиторию
                    var favRoomId = GetFavRoom(victim.Task.TeacherID);
                    if (favRoomId == -1) continue;

                    // Кто там стоит сейчас в это время?
                    var occupier = _placedLessons.FirstOrDefault(x =>
                        x.RoomID == favRoomId &&
                        x.Day == victim.Day &&
                        x.Pair == victim.Pair &&
                        WeeksIntersect(x.WeekType, victim.WeekType));

                    if (occupier != null)
                    {
                        // Если там стоит кто-то без абсолютного приоритета - ВЫГОНЯЕМ ЕГО
                        if (!occupier.Task.HasAbsolutePriority)
                        {
                            // Пытаемся переселить оккупанта в комнату жертвы (СВОП)
                            if (CanSwap(victim, occupier))
                            {
                                PerformSwap(victim, occupier);
                                improved = true;
                            }
                        }
                    }
                    else
                    {
                        // Комната свободна (странно, почему мы туда не встали?), просто переезжаем
                        if (!IsRoomBusy(favRoomId, victim.WeekType, victim.Day, victim.Pair))
                        {
                            MoveLesson(victim, favRoomId);
                            improved = true;
                        }
                    }
                }
                if (!improved) break; // Если улучшений нет, выходим
            }
        }

        private bool CanSwap(PlacedLesson a, PlacedLesson b)
        {
            // Проверяем, подходит ли комната A для урока B (компьютеры и т.д.)
            var roomA = _rooms.First(r => r.RoomID == a.RoomID);
            var roomB = _rooms.First(r => r.RoomID == b.RoomID);

            if (b.Task.RequiresComputers && !roomA.HasComputers) return false;
            if (a.Task.RequiresComputers && !roomB.HasComputers) return false;

            return true;
        }

        private void PerformSwap(PlacedLesson a, PlacedLesson b)
        {
            // Меняем RoomID местами
            int tempRoom = a.RoomID;
            string tempNum = a.RoomNumber;

            // Освобождаем старые места в матрице
            SetRoomBusy(a.RoomID, a.WeekType, a.Day, a.Pair, false);
            SetRoomBusy(b.RoomID, b.WeekType, b.Day, b.Pair, false);

            // Меняем в объектах
            a.RoomID = b.RoomID;
            a.RoomNumber = b.RoomNumber;
            b.RoomID = tempRoom;
            b.RoomNumber = tempNum;

            // Занимаем новые
            SetRoomBusy(a.RoomID, a.WeekType, a.Day, a.Pair, true);
            SetRoomBusy(b.RoomID, b.WeekType, b.Day, b.Pair, true);
        }

        private void MoveLesson(PlacedLesson lesson, int newRoomId)
        {
            var newRoom = _rooms.First(r => r.RoomID == newRoomId);
            SetRoomBusy(lesson.RoomID, lesson.WeekType, lesson.Day, lesson.Pair, false);
            lesson.RoomID = newRoomId;
            lesson.RoomNumber = newRoom.Number;
            SetRoomBusy(lesson.RoomID, lesson.WeekType, lesson.Day, lesson.Pair, true);
        }

        // --- ВСПОМОГАТЕЛЬНЫЕ ---

        private void ApplySlot(LessonTask lesson, ScheduleSlot slot)
        {
            _teachersCache[lesson.TeacherID].Book(slot.WeekType, slot.Day, slot.Pair);
            SetRoomBusy(slot.RoomID, slot.WeekType, slot.Day, slot.Pair, true);

            if (!_groupsCache.ContainsKey(lesson.GroupName)) _groupsCache[lesson.GroupName] = new GroupProfile();
            _groupsCache[lesson.GroupName].Book(slot.WeekType, slot.Day, slot.Pair);

            _placedLessons.Add(new PlacedLesson
            {
                Task = lesson,
                Day = slot.Day,
                Pair = slot.Pair,
                WeekType = slot.WeekType,
                RoomID = slot.RoomID,
                RoomNumber = slot.RoomNumber
            });
        }

        private void SetRoomBusy(int roomId, int week, int day, int pair, bool busy)
        {
            if (!_roomSchedule.ContainsKey(roomId)) return;
            if (week == 0)
            {
                _roomSchedule[roomId][0, day, pair] = busy;
                _roomSchedule[roomId][1, day, pair] = busy;
                _roomSchedule[roomId][2, day, pair] = busy;
            }
            else
            {
                _roomSchedule[roomId][week, day, pair] = busy;
            }
        }

        private bool IsRoomBusy(int roomId, int week, int day, int pair)
        {
            if (!_roomSchedule.ContainsKey(roomId)) return false;
            var sch = _roomSchedule[roomId];
            if (week == 0) return sch[1, day, pair] || sch[2, day, pair];
            return sch[week, day, pair] || sch[0, day, pair];
        }

        private bool IsGroupBusy(string group, int week, int day, int pair)
        {
            if (!_groupsCache.ContainsKey(group)) return false;
            return _groupsCache[group].IsBusy(week, day, pair);
        }

        private bool HasAdjacentPairs(TeacherProfile t, int day, int pair)
        {
            // Есть ли пара до или после?
            return t.IsBusy(0, day, pair - 1) || t.IsBusy(0, day, pair + 1);
        }

        private int GetTeacherId(string name)
        {
            var t = _teachersCache.FirstOrDefault(x => x.Value.Name == name).Value;
            if (t != null) return t.ID;
            int hash = name.GetHashCode();
            if (!_teachersCache.ContainsKey(hash)) _teachersCache[hash] = new TeacherProfile(hash) { Name = name };
            return hash;
        }

        private bool IsRoomPriority4(int tId, int rId)
        {
            return _teachersCache[tId].RoomPriorities.ContainsKey(rId) && _teachersCache[tId].RoomPriorities[rId] == 4;
        }

        private int GetFavRoom(int tId)
        {
            var t = _teachersCache[tId];
            var fav = t.RoomPriorities.FirstOrDefault(x => x.Value == 4);
            return fav.Key == 0 ? -1 : fav.Key; // 0 if not found struct default
        }

        private bool WeeksIntersect(int w1, int w2)
        {
            if (w1 == 0 || w2 == 0) return true;
            return w1 == w2;
        }

        private List<ScheduleItem> ConvertToResult()
        {
            return _placedLessons.Select(p => new ScheduleItem
            {
                GroupName = p.Task.GroupName,
                SubjectName = p.Task.SubjectName,
                TeacherName = p.Task.TeacherName,
                RoomNumber = p.RoomNumber,
                DayOfWeek = p.Day,
                PairNumber = p.Pair,
                WeekType = p.WeekType,
                LessonType = (int)p.Task.Type
            }).ToList();
        }

        private void InitializeData()
        {
            var availabilities = DbHelper.GetTeacherAvailabilities();
            var prefs = DbHelper.GetTeacherRoomPrefs();

            foreach (var av in availabilities)
            {
                if (!_teachersCache.ContainsKey(av.TeacherId))
                    _teachersCache[av.TeacherId] = new TeacherProfile(av.TeacherId);
                _teachersCache[av.TeacherId].SetAvailable(av.DayIdx, av.PairIdx);
            }

            foreach (var pref in prefs)
            {
                if (!_teachersCache.ContainsKey(pref.TeacherID))
                    _teachersCache[pref.TeacherID] = new TeacherProfile(pref.TeacherID);
                _teachersCache[pref.TeacherID].RoomPriorities[pref.RoomID] = pref.Priority;
            }

            foreach (var r in _rooms)
            {
                _roomSchedule[r.RoomID] = new bool[3, 6, MAX_PAIRS + 1];
            }
        }

        // --- ВНУТРЕННИЕ КЛАССЫ ---
        private class PlacedLesson
        {
            public LessonTask Task;
            public int Day;
            public int Pair;
            public int WeekType;
            public int RoomID;
            public string RoomNumber;
        }

        private class LessonTask
        {
            public string SubjectName;
            public string GroupName;
            public string TeacherName;
            public int TeacherID;
            public LessonType Type;
            public int WeekType;
            public bool RequiresComputers;
            public bool HasAbsolutePriority;
            public int PriorityScore;

            public LessonTask(AcademicPlanItem plan, LessonType type, int week, string teacher, int tId, int absolutePriority)
            {
                SubjectName = plan.SubjectName;
                GroupName = plan.GroupName;
                TeacherName = teacher;
                TeacherID = tId;
                Type = type;
                WeekType = week;
                RequiresComputers = (type == LessonType.Lab) || (type == LessonType.Practice && plan.SubjectName.ToLower().Contains("информ")); // Упрощено
                HasAbsolutePriority = (absolutePriority == 1);

                PriorityScore = 0;
                if (HasAbsolutePriority) PriorityScore += 1000; // Самые важные
                if (type == LessonType.Lecture) PriorityScore += 100;
                if (RequiresComputers) PriorityScore += 50;
            }
        }

        private class ScheduleSlot
        {
            public int Day, Pair, RoomID, WeekType;
            public string RoomNumber;
        }

        private class TeacherProfile
        {
            public int ID;
            public string Name;
            // 6 дней, 7 пар (0-6)
            public bool[,] Availability = new bool[6, 7];
            public bool[,,] Schedule = new bool[3, 6, 7];
            public Dictionary<int, int> RoomPriorities = new Dictionary<int, int>();

            public TeacherProfile(int id)
            {
                ID = id;
                for (int d = 0; d < 6; d++) for (int p = 1; p <= 6; p++) Availability[d, p] = true;
            }

            public void SetAvailable(int day, int pair)
            {
                if (day >= 0 && day < 6 && pair >= 1 && pair <= 6) Availability[day, pair] = true;
            }

            public bool IsAvailable(int day, int pair) => (day >= 0 && day < 6 && pair >= 1 && pair <= 6) && Availability[day, pair];

            public bool IsBusy(int week, int day, int pair)
            {
                if (day < 0 || day >= 6 || pair < 1 || pair > 6) return false;
                if (week == 0) return Schedule[1, day, pair] || Schedule[2, day, pair];
                return Schedule[week, day, pair] || Schedule[0, day, pair];
            }

            public void Book(int week, int day, int pair)
            {
                if (day < 0 || day >= 6 || pair < 1 || pair > 6) return;
                if (week == 0) { Schedule[0, day, pair] = true; Schedule[1, day, pair] = true; Schedule[2, day, pair] = true; }
                else Schedule[week, day, pair] = true;
            }
        }

        private class GroupProfile
        {
            public bool[,,] Schedule = new bool[3, 6, 7];
            public bool IsBusy(int week, int day, int pair)
            {
                if (pair < 1 || pair > 6) return false;
                if (week == 0) return Schedule[1, day, pair] || Schedule[2, day, pair];
                return Schedule[week, day, pair] || Schedule[0, day, pair];
            }
            public void Book(int week, int day, int pair)
            {
                if (pair < 1 || pair > 6) return;
                if (week == 0) { Schedule[0, day, pair] = true; Schedule[1, day, pair] = true; Schedule[2, day, pair] = true; }
                else Schedule[week, day, pair] = true;
            }
        }
    }
}