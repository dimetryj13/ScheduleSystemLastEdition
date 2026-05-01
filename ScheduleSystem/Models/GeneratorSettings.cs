using System;

namespace ScheduleSystem.Models
{
    public enum GenerationMode
    {
        Fast = 0,
        Balanced = 1,
        DeepAI = 2
    }

    public class GeneratorSettings
    {
        // Связь с легаси-кодом
        public int AlgorithmMode
        {
            get => (int)Mode;
            set => Mode = (GenerationMode)value;
        }

        public GenerationMode Mode { get; set; } = GenerationMode.DeepAI;

        public bool UseSaturday { get; set; } = false;
        public int MaxPairsPerDay { get; set; } = 6; // Строго 6 по вашей просьбе
        public bool MergeStreams { get; set; } = true;
        public int OptimizationCycles { get; set; } = 1;

        // === ВЕСОВЫЕ КОЭФФИЦИЕНТЫ (Для ползунков) ===
        // Диапазон обычно 0-100, но в формуле будем умножать

        // Насколько важно соблюдать приоритет аудитории (0-4)
        public int RoomPriorityWeight { get; set; } = 80;

        // Штраф за окно студентам
        public int StudentWindowPenalty { get; set; } = 70;

        // Штраф за окно преподавателю
        public int TeacherWindowPenalty { get; set; } = 60;

        // Штраф за позднюю пару (5-6 пара)
        public int LatePairPenalty { get; set; } = 30;

        // Бонус за "компактность" (чтобы пары шли подряд)
        public int CompactnessBonus { get; set; } = 20;
    }
}