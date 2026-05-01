using System;
using System.Collections.Generic;
using System.Linq;
using ScheduleSystem.Models;
using static ScheduleSystem.DbHelper;

namespace ScheduleSystem.Logic
{
    public class EvaluationResult
    {
        public bool IsValid { get; set; } = true;
        public int PenaltyScore { get; set; } = 0;
        public List<string> Messages { get; set; } = new List<string>();
    }

    public class ScheduleEvaluator
    {
        private readonly GeneratorSettings _settings;
        private readonly List<TeacherBan> _teacherBans;

        public ScheduleEvaluator(GeneratorSettings settings, List<TeacherBan> bans)
        {
            _settings = settings;
            _teacherBans = bans ?? new List<TeacherBan>();
        }

        public EvaluationResult Evaluate(
            SchedulingTask task,
            int day,
            int pair,
            RoomInfo room,
            List<ScheduleItem> currentSchedule)
        {
            var result = new EvaluationResult();

            // 1. === ГЛАВНАЯ ПРОВЕРКА: ЗАПРЕТЫ ИЗ БД ===
            if (!string.IsNullOrEmpty(task.TeacherName))
            {
                var isBanned = _teacherBans.Any(b =>
                    b.TeacherName == task.TeacherName &&
                    b.Day == day &&
                    b.Pair == pair);

                if (isBanned)
                {
                    result.IsValid = false;
                    result.Messages.Add($"⛔ Запрет из БД (Преподаватель занят)");
                    return result;
                }
            }

            // 2. === ПРОВЕРКА СМЕНЫ (ОТКЛЮЧЕНА) ===
            // Раньше тут мы запрещали 1-ю пару магистрам.
            // Теперь просто проверяем, чтобы пара была в разумных пределах (1-8).
            if (pair < 1)
            {
                result.IsValid = false;
                return result;
            }

            // 3. Занятость аудитории (с учетом мигалок)
            var roomConflict = currentSchedule.FirstOrDefault(s =>
                s.DayOfWeek == day &&
                s.PairNumber == pair &&
                s.RoomNumber == room.Number &&
                WeeksIntersect(task.WeekType, s.WeekType));

            if (roomConflict != null)
            {
                result.IsValid = false;
                result.Messages.Add($"Аудитория занята ({roomConflict.GroupName})");
                return result;
            }

            // 4. Занятость группы
            foreach (var groupName in task.GroupNames)
            {
                var groupConflict = currentSchedule.FirstOrDefault(s =>
                    s.DayOfWeek == day &&
                    s.PairNumber == pair &&
                    s.GroupName == groupName &&
                    WeeksIntersect(task.WeekType, s.WeekType));

                if (groupConflict != null)
                {
                    result.IsValid = false;
                    result.Messages.Add($"Группа {groupName} занята");
                    return result;
                }
            }

            // 5. Занятость преподавателя в другой группе
            if (!string.IsNullOrEmpty(task.TeacherName))
            {
                var teacherConflict = currentSchedule.FirstOrDefault(s =>
                    s.DayOfWeek == day &&
                    s.PairNumber == pair &&
                    s.TeacherName == task.TeacherName &&
                    WeeksIntersect(task.WeekType, s.WeekType));

                if (teacherConflict != null)
                {
                    result.IsValid = false;
                    result.Messages.Add($"Преподаватель ведет пару в {teacherConflict.RoomNumber}");
                    return result;
                }
            }

            // 6. Компьютеры
            if (task.RequiresComputers && !room.HasComputers)
            {
                result.IsValid = false;
                result.Messages.Add("Нужны компьютеры");
                return result;
            }

            // === ШТРАФЫ ===
            // Штраф за поздние пары (берем из настроек)
            if (pair > 4) result.PenaltyScore += _settings.LatePairPenalty;

            return result;
        }

        // Вспомогательный метод (упрощен до предела)
        private int GetMinPairForGroup(string groupName)
        {
            return 1; // ВСЕМ МОЖНО К 1-Й ПАРЕ!
        }

        private bool IsMagistracy(string name) => false; // Отключено
        private bool IsSeniorCourse(string name) => false; // Отключено

        private bool WeeksIntersect(int w1, int w2)
        {
            if (w1 == 0 || w2 == 0) return true;
            return w1 == w2;
        }
    }
}