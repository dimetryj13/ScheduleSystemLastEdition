using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using ScheduleSystem.Data;
using ScheduleSystem.Models;
using static ScheduleSystem.DbHelper;

namespace ScheduleSystem.Logic
{
    public class ScheduleGeneratorService
    {
        private readonly GeneratorSettings _settings;
        private ScheduleEvaluator _evaluator;
        private readonly ScheduleRepository _repo;
        private List<ScheduleItem> _schedule;

        // Кеш данных о размере групп
        private Dictionary<string, int> _groupSizes;

        public List<string> GenerationErrors { get; private set; } = new List<string>();
        private Random _rnd = new Random();

        public ScheduleGeneratorService(GeneratorSettings settings)
        {
            _settings = settings;
            _repo = new ScheduleRepository();
            _schedule = new List<ScheduleItem>();
        }

        public void GenerateAndSave()
        {
            GenerationErrors.Clear();
            _schedule.Clear(); // Очищаем перед стартом

            // 1. ЗАГРУЗКА ДАННЫХ
            var rooms = DbHelper.GetAllRooms();
            var planItems = DbHelper.GetFullAcademicPlan();
            var teacherBans = DbHelper.GetTeacherBans();
            _groupSizes = DbHelper.GetGroupStudentCounts();

            // Инициализируем оценщик (он нужен и старому, и новому алгоритму)
            _evaluator = new ScheduleEvaluator(_settings, teacherBans);

            // =========================================================
            // 3. ВЫБОР И ЗАПУСК АЛГОРИТМА (СУТЬ ИЗМЕНЕНИЙ)
            // =========================================================

            // Если выбран режим DeepAI (Умный алгоритм)
            if (_settings.Mode == GenerationMode.DeepAI)
            {
                // --- ЗАПУСК НОВОГО АЛГОРИТМА ---
                var deepOptimizer = new DeepScheduleOptimizer(_settings);

                // Он сам делает всю работу: разворачивает план, считает приоритеты и строит расписание
                _schedule = deepOptimizer.Generate(planItems, rooms);

                // Забираем ошибки, если были
                if (deepOptimizer.Errors.Count > 0)
                {
                    GenerationErrors.AddRange(deepOptimizer.Errors);
                }
            }
            else
            {
                // --- ЗАПУСК СТАРОГО АЛГОРИТМА (Твой оригинальный код) ---

                // 2. ГЕНЕРАЦИЯ ЗАДАЧ (Tasks)
                var tasks = CreateTasks(planItems);

                // Цикл попыток (сохраняем твою логику ретраев для старых режимов)
                int maxRetries = (_settings.Mode == GenerationMode.Balanced) ? 5 : 1;
                bool success = false;

                for (int attempt = 1; attempt <= maxRetries; attempt++)
                {
                    _schedule.Clear(); // Чистим перед новой попыткой

                    // Перемешиваем задачи (кроме первой попытки)
                    if (attempt > 1) tasks = tasks.OrderBy(x => _rnd.Next()).ToList();

                    // Сортировка очереди
                    var queue = tasks
                        .OrderByDescending(t => t.GroupNames.Count)
                        .ThenByDescending(t => t.WeekType != 0)
                        .ThenByDescending(t => t.RequiresComputers)
                        .ToList();

                    // Выбор старого метода
                    if (_settings.Mode == GenerationMode.Fast)
                    {
                        RunSimpleAlgorithm(queue, rooms);
                    }
                    else
                    {
                        RunAdvancedAlgorithm(queue, rooms);
                    }

                    // Валидация
                    var criticalErrors = VerifyResult();

                    // Критерий успеха: нет ошибок и расставлено > 95%
                    if (criticalErrors.Count == 0 && CountPlaced(tasks) > tasks.Count * 0.95)
                    {
                        success = true;
                        break;
                    }
                }

                // Отчет о неудачах старого алгоритма
                if (!success && _settings.Mode == GenerationMode.Balanced)
                {
                    GenerationErrors.Add("⚠️ Старый алгоритм не нашел идеального решения.");
                }

                // Добавляем нерасставленные задачи в отчет (для старого алгоритма)
                var placedSignatures = _schedule.Select(s => s.SubjectName + s.GroupName + s.WeekType).ToHashSet();
                foreach (var t in tasks)
                {
                    if (!t.GroupNames.All(g => placedSignatures.Contains(t.SubjectName + g + t.WeekType)))
                    {
                        GenerationErrors.Add($"❌ Не влезло: {t.SubjectName} ({t.GroupNames[0]})");
                    }
                }
            }

            // =========================================================
            // 4. СОХРАНЕНИЕ (ОБЩЕЕ ДЛЯ ВСЕХ)
            // =========================================================

            // Удаляем старое
            using (var conn = DbHelper.GetConnection())
            {
                conn.Open();
                new System.Data.OleDb.OleDbCommand("DELETE FROM Schedule", conn).ExecuteNonQuery();
            }

            // Сохраняем новое
            SaveToDatabase();

            // Финальная проверка на коллизии (на всякий случай)
            var finalErrors = VerifyResult();
            if (finalErrors.Count > 0) GenerationErrors.AddRange(finalErrors);
        }
        // --- РЕЖИМЫ ---

        private void RunSimpleAlgorithm(List<SchedulingTask> queue, List<RoomInfo> rooms)
        {
            foreach (var task in queue) TryAssignTask(task, rooms);
        }

        private void RunAdvancedAlgorithm(List<SchedulingTask> queue, List<RoomInfo> rooms)
        {
            foreach (var task in queue)
            {
                if (!TryAssignTask(task, rooms))
                    TryResolveConflict(task, rooms); // Пытаемся подвинуть мешающих
            }
        }

        private void RunIntellectualOptimization(List<SchedulingTask> queue, List<RoomInfo> rooms)
        {
            // Сначала заполняем базу
            RunAdvancedAlgorithm(queue, rooms);

            // Затем цикл улучшения (тряска)
            // (Здесь можно добавить дополнительную логику свопов, но пока полагаемся на Retry Loop)
        }

        // --- ЛОГИКА РАЗМЕЩЕНИЯ ---

        private bool TryAssignTask(SchedulingTask task, List<RoomInfo> rooms)
        {
            int maxDays = _settings.UseSaturday ? 6 : 5;

            // Умный фильтр аудиторий
            int neededCapacity = 0;
            foreach (var g in task.GroupNames) neededCapacity += _groupSizes.ContainsKey(g) ? _groupSizes[g] : 25;

            var suitableRooms = rooms.Where(r =>
                r.Capacity >= neededCapacity &&
                (!task.RequiresComputers || r.HasComputers) &&
                (string.IsNullOrEmpty(task.FixedRoom) || r.Number == task.FixedRoom) &&
                (string.IsNullOrEmpty(task.ForbiddenRoom) || r.Number != task.ForbiddenRoom)
            ).ToList();

            // Перебор слотов
            for (int d = 1; d <= maxDays; d++)
            {
                for (int p = 1; p <= _settings.MaxPairsPerDay; p++)
                {
                    foreach (var room in suitableRooms)
                    {
                        var check = _evaluator.Evaluate(task, d, p, room, _schedule);
                        if (check.IsValid)
                        {
                            AddToSchedule(task, d, p, room);
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private bool TryResolveConflict(SchedulingTask task, List<RoomInfo> rooms)
        {
            int maxDays = _settings.UseSaturday ? 6 : 5;

            // 1. Фильтруем аудитории (по вместимости и компам)
            int neededCapacity = 0;
            foreach (var g in task.GroupNames) neededCapacity += _groupSizes.ContainsKey(g) ? _groupSizes[g] : 25;

            var suitableRooms = rooms.Where(r =>
                r.Capacity >= neededCapacity &&
                (!task.RequiresComputers || r.HasComputers) &&
                (string.IsNullOrEmpty(task.FixedRoom) || r.Number == task.FixedRoom) &&
                (string.IsNullOrEmpty(task.ForbiddenRoom) || r.Number != task.ForbiddenRoom)
            ).ToList();

            for (int d = 1; d <= maxDays; d++)
            {
                for (int p = 1; p <= _settings.MaxPairsPerDay; p++)
                {
                    foreach (var room in suitableRooms)
                    {
                        // 2. Ищем, кто мешает
                        var conflicts = _schedule.Where(s =>
                            s.DayOfWeek == d && s.PairNumber == p && s.RoomNumber == room.Number &&
                            WeeksIntersect(task.WeekType, s.WeekType)).ToList();

                        // 3. Если мешает ровно ОДНА запись (жертва), пробуем рокировку
                        if (conflicts.Count == 1)
                        {
                            var victim = conflicts[0];

                            // --- ФАНТОМНАЯ ПРОВЕРКА ---

                            // Шаг А: Временно убираем жертву из расписания
                            _schedule.Remove(victim);

                            // Шаг Б: Спрашиваем Оценщика: "А теперь мне (task) сюда можно?"
                            var check = _evaluator.Evaluate(task, d, p, room, _schedule);

                            if (check.IsValid)
                            {
                                // Шаг В: Если нам можно, ищем новый дом для жертвы
                                var victimTask = new SchedulingTask
                                {
                                    GroupNames = new List<string> { victim.GroupName },
                                    SubjectName = victim.SubjectName,
                                    TeacherName = victim.TeacherName,
                                    WeekType = victim.WeekType,
                                    Type = (LessonType)victim.LessonType,

                                    // === ИСПРАВЛЕНИЕ ОШИБКИ ЗДЕСЬ ===
                                    // Не присваиваем RequiresComputers, а ставим конкретные флаги
                                    RequiresComputersForPractice = false,
                                    RequiresComputersForLabs = (victim.LessonType == (int)LessonType.Lab), // Если это Лаба, то ПК нужны
                                    FixedRoom = "", // Упрощение: при перемещении теряем жесткую привязку (если она была)
                                    ForbiddenRoom = ""
                                };

                                if (TryAssignTask(victimTask, rooms))
                                {
                                    // УСПЕХ! Жертва переехала, мы занимаем место.
                                    AddToSchedule(task, d, p, room);
                                    return true;
                                }
                            }

                            // Шаг Г: Если что-то не вышло - возвращаем жертву на место
                            _schedule.Add(victim);
                        }
                    }
                }
            }
            return false;
        }

        private void AddToSchedule(SchedulingTask task, int day, int pair, RoomInfo room)
        {
            foreach (var groupName in task.GroupNames)
            {
                _schedule.Add(new ScheduleItem
                {
                    GroupName = groupName,
                    SubjectName = task.SubjectName,
                    TeacherName = task.TeacherName,
                    RoomNumber = room.Number,
                    DayOfWeek = day,
                    PairNumber = pair,
                    LessonType = (int)task.Type,
                    WeekType = task.WeekType
                });
            }
        }

        // --- ВСПОМОГАТЕЛЬНЫЕ ---

        private List<SchedulingTask> CreateTasks(List<AcademicPlanItem> plan)
        {
            var tasks = new List<SchedulingTask>();
            int toggle = 1;

            foreach (var row in plan)
            {
                // Лекции (Компьютеры обычно не нужны)
                AddTasksForType(tasks, row.LectureInWeek, row.GroupName, row.SubjectName, row.TeacherLecture,
                    LessonType.Lecture, false, false, row.FixedRoom, row.ForbiddenRoom, ref toggle);

                // Практики (Компьютеры нужны, если в названии "Информ" или "Програм")
                bool pracPc = IsItSubject(row.SubjectName);
                AddTasksForType(tasks, row.PracticeInWeek, row.GroupName, row.SubjectName, row.TeacherPractice,
                    LessonType.Practice, pracPc, false, row.FixedRoom, row.ForbiddenRoom, ref toggle);

                // Лабы (Компьютеры всегда нужны)
                AddTasksForType(tasks, row.LabsInWeek, row.GroupName, row.SubjectName, row.TeacherPractice,
                    LessonType.Lab, false, true, row.FixedRoom, row.ForbiddenRoom, ref toggle);
            }

            if (_settings.MergeStreams) tasks = MergeTasksIntoStreams(tasks);
            return tasks;
        }

        private bool IsItSubject(string name)
        {
            string n = name.ToLower();
            return n.Contains("информ") || n.Contains("програм") || n.Contains("компьют") || n.Contains("эвм");
        }

        private void AddTasksForType(List<SchedulingTask> list, int hours, string grp, string subj, string teach,
            LessonType type, bool reqPracPc, bool reqLabPc, string fix, string forbid, ref int toggle)
        {
            if (hours <= 0) return;
            int full = hours / 2;
            bool half = (hours % 2) != 0;

            for (int i = 0; i < full; i++)
                list.Add(new SchedulingTask
                {
                    GroupNames = new List<string> { grp },
                    SubjectName = subj,
                    TeacherName = teach,
                    Type = type,
                    RequiresComputersForPractice = reqPracPc,
                    RequiresComputersForLabs = reqLabPc,
                    FixedRoom = fix,
                    ForbiddenRoom = forbid,
                    WeekType = 0
                });

            if (half)
            {
                list.Add(new SchedulingTask
                {
                    GroupNames = new List<string> { grp },
                    SubjectName = subj,
                    TeacherName = teach,
                    Type = type,
                    RequiresComputersForPractice = reqPracPc,
                    RequiresComputersForLabs = reqLabPc,
                    FixedRoom = fix,
                    ForbiddenRoom = forbid,
                    WeekType = toggle
                });
                toggle = (toggle == 1) ? 2 : 1;
            }
        }

        private List<SchedulingTask> MergeTasksIntoStreams(List<SchedulingTask> raw)
        {
            var res = new List<SchedulingTask>();
            var lectures = raw.Where(t => t.Type == LessonType.Lecture).GroupBy(t => new { t.SubjectName, t.TeacherName, t.WeekType });
            foreach (var g in lectures)
            {
                var list = g.ToList();
                if (list.Count > 1) res.Add(new SchedulingTask
                {
                    SubjectName = g.Key.SubjectName,
                    TeacherName = g.Key.TeacherName,
                    WeekType = g.Key.WeekType,
                    Type = LessonType.Lecture,
                    GroupNames = list.SelectMany(x => x.GroupNames).Distinct().ToList()
                });
                else res.Add(list.First());
            }
            res.AddRange(raw.Where(t => t.Type != LessonType.Lecture));
            return res;
        }

        private int CountPlaced(List<SchedulingTask> tasks)
        {
            var placedSignatures = _schedule.Select(s => s.SubjectName + s.GroupName + s.WeekType).ToHashSet();
            return tasks.Count(t => t.GroupNames.All(g => placedSignatures.Contains(t.SubjectName + g + t.WeekType)));
        }

        private List<string> VerifyResult()
        {
            var errors = new List<string>();
            for (int i = 0; i < _schedule.Count; i++)
                for (int j = i + 1; j < _schedule.Count; j++)
                {
                    var A = _schedule[i]; var B = _schedule[j];
                    if (A.DayOfWeek == B.DayOfWeek && A.PairNumber == B.PairNumber &&
                       (A.WeekType == 0 || B.WeekType == 0 || A.WeekType == B.WeekType))
                    {
                        if (A.RoomNumber == B.RoomNumber) errors.Add($"🔥 Аудитория {A.RoomNumber} занята дважды!");
                        if (A.GroupName == B.GroupName) errors.Add($"🔥 Группа {A.GroupName} клонирована!");
                        if (A.TeacherName == B.TeacherName && !string.IsNullOrEmpty(A.TeacherName))
                            errors.Add($"🔥 Преподаватель {A.TeacherName} клонирован!");
                    }
                }
            return errors.Distinct().ToList();
        }

        private bool WeeksIntersect(int w1, int w2)
        {
            if (w1 == 0 || w2 == 0) return true;
            return w1 == w2;
        }

        private void SaveToDatabase()
        {
            foreach (var item in _schedule)
            {
                _repo.SaveLesson(item.GroupName, item.DayOfWeek, item.PairNumber, item.WeekType, item.SubjectName, item.TeacherName, item.RoomNumber, item.LessonType);
            }
        }
    }
}