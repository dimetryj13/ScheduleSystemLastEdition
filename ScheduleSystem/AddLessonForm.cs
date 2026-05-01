using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ScheduleSystem.Data;
using ScheduleSystem.Logic; // Подключаем логику
using ScheduleSystem.Models;

namespace ScheduleSystem
{
    public partial class AddLessonForm : Form
    {
        // Данные для возврата
        public string SelectedSubject { get; private set; }
        public string SelectedTeacher { get; private set; }
        public string SelectedRoom { get; private set; }
        public int SelectedType { get; private set; }
        public bool IsSaved { get; private set; } = false;

        // Контекст для проверки (чтобы знать день и время)
        private string _groupName;
        private string _dayName;
        private int _pairNumber;
        private int _dayIndex; // 1..6

        // UI Элементы
        private ComboBox cmbSubject;
        private ComboBox cmbTeacher;
        private ComboBox cmbRoom;
        private ComboBox cmbType;
        private Label lblValidationStatus; // <-- НОВЫЙ ЭЛЕМЕНТ ДЛЯ ПОДСКАЗОК

        // "Мозги" для проверки
        private ScheduleEvaluator _evaluator;
        private List<ScheduleItem> _currentSchedule; // Все расписание для проверки коллизий
        private List<AcademicPlanItem> _groupPlan;
        private List<RoomInfo> _allRooms;

        public AddLessonForm(string groupName, string day, int pair, string weekType,
                             string currentSubj = "", string currentTeach = "", string currentRoom = "")
        {
            _groupName = groupName;
            _dayName = day;
            _pairNumber = pair;
            _dayIndex = GetDayIndex(day);

            InitializeComponent();

            // Инициализируем "Мозг" с дефолтными настройками для проверки
            var bans = DbHelper.GetTeacherBans();
            _evaluator = new ScheduleEvaluator(new GeneratorSettings(), bans);
            this.Text = $"Редактор: {groupName} | {day}, пара {pair}";
            this.Size = new Size(500, 450);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;

            // Подгружаем данные для проверок
            LoadContextData();

            SetupUI(currentSubj, currentTeach, currentRoom);
        }

        private int GetDayIndex(string day)
        {
            string[] days = { "Понедельник", "Вторник", "Среда", "Четверг", "Пятница", "Суббота" };
            int idx = Array.IndexOf(days, day);
            return idx + 1; // 1..6
        }

        private void LoadContextData()
        {
            // 1. Грузим расписание, чтобы проверять занятость
            var repo = new ScheduleRepository();
            _currentSchedule = repo.GetAllSchedule();

            // 2. Грузим план группы
            _groupPlan = DbHelper.GetFullAcademicPlan().Where(p => p.GroupName == _groupName).ToList();

            // 3. Грузим аудитории
            _allRooms = DbHelper.GetAllRooms();
        }

        private void SetupUI(string curSubj, string curTeach, string curRoom)
        {
            int y = 20;
            int labelW = 100;
            int fieldW = 300;
            int x = 20;

            // Предмет
            var lblSubj = new Label { Text = "Предмет:", Location = new Point(x, y), Width = labelW };
            cmbSubject = new ComboBox { Location = new Point(x + labelW, y), Width = fieldW, DropDownStyle = ComboBoxStyle.DropDownList };
            // Заполняем предметами из плана
            var subjects = _groupPlan.Select(p => p.SubjectName).Distinct().ToArray();
            cmbSubject.Items.AddRange(subjects);
            if (!string.IsNullOrEmpty(curSubj) && subjects.Contains(curSubj)) cmbSubject.SelectedItem = curSubj;
            cmbSubject.SelectedIndexChanged += CmbSubject_Changed; // Авто-подстановка учителя
            cmbSubject.SelectedIndexChanged += (s, e) => ValidateInput(); // Проверка при изменении
            this.Controls.Add(lblSubj);
            this.Controls.Add(cmbSubject);

            y += 40;

            // Тип занятия
            var lblType = new Label { Text = "Тип:", Location = new Point(x, y), Width = labelW };
            cmbType = new ComboBox { Location = new Point(x + labelW, y), Width = fieldW, DropDownStyle = ComboBoxStyle.DropDownList };
            cmbType.Items.AddRange(new object[] { "Лекция", "Практика", "Лабораторная" });
            cmbType.SelectedIndex = 0;
            cmbType.SelectedIndexChanged += (s, e) => ValidateInput();
            this.Controls.Add(lblType);
            this.Controls.Add(cmbType);

            y += 40;

            // Преподаватель
            var lblTeach = new Label { Text = "Преподаватель:", Location = new Point(x, y), Width = labelW };
            cmbTeacher = new ComboBox { Location = new Point(x + labelW, y), Width = fieldW, DropDownStyle = ComboBoxStyle.DropDown }; // Можно вводить вручную
            // Загрузим всех преподавателей для удобства
            var allTeachers = _currentSchedule.Select(s => s.TeacherName).Distinct().OrderBy(t => t).ToArray();
            cmbTeacher.Items.AddRange(allTeachers);
            if (!string.IsNullOrEmpty(curTeach)) cmbTeacher.Text = curTeach;
            cmbTeacher.TextChanged += (s, e) => ValidateInput();
            this.Controls.Add(lblTeach);
            this.Controls.Add(cmbTeacher);

            y += 40;

            // Аудитория
            var lblRoom = new Label { Text = "Аудитория:", Location = new Point(x, y), Width = labelW };
            cmbRoom = new ComboBox { Location = new Point(x + labelW, y), Width = fieldW, DropDownStyle = ComboBoxStyle.DropDownList };
            cmbRoom.Items.AddRange(_allRooms.Select(r => r.Number).ToArray());
            if (!string.IsNullOrEmpty(curRoom)) cmbRoom.SelectedItem = curRoom;
            cmbRoom.SelectedIndexChanged += (s, e) => ValidateInput();
            this.Controls.Add(lblRoom);
            this.Controls.Add(cmbRoom);

            y += 50;

            // === ПАНЕЛЬ ПОДСКАЗОК (Нейро-Ассистент) ===
            var grpStatus = new GroupBox { Text = "Анализ конфликтов", Location = new Point(x, y), Size = new Size(400, 100) };
            lblValidationStatus = new Label
            {
                Text = "Выберите параметры для проверки...",
                Dock = DockStyle.Fill,
                ForeColor = Color.Gray,
                Font = new Font("Segoe UI", 9, FontStyle.Bold),
                Padding = new Padding(5)
            };
            grpStatus.Controls.Add(lblValidationStatus);
            this.Controls.Add(grpStatus);

            y += 110;

            // Кнопки
            var btnSave = new Button { Text = "Сохранить", Location = new Point(x + labelW, y), Width = 100, BackColor = Color.LightGreen };
            btnSave.Click += BtnSave_Click;
            this.Controls.Add(btnSave);

            var btnCancel = new Button { Text = "Отмена", Location = new Point(x + labelW + 110, y), Width = 100 };
            btnCancel.Click += (s, e) => this.Close();
            this.Controls.Add(btnCancel);

            // Запускаем первую проверку сразу
            ValidateInput();
        }

        // Авто-подбор учителя и типа при выборе предмета
        private void CmbSubject_Changed(object sender, EventArgs e)
        {
            if (cmbSubject.SelectedItem == null) return;
            string subj = cmbSubject.SelectedItem.ToString();
            var plan = _groupPlan.FirstOrDefault(p => p.SubjectName == subj);

            if (plan != null)
            {
                if (plan.LectureInWeek > 0)
                {
                    cmbType.SelectedIndex = 0; // Лекция
                    cmbTeacher.Text = plan.TeacherLecture;
                }
                else
                {
                    cmbType.SelectedIndex = 1; // Практика
                    cmbTeacher.Text = plan.TeacherPractice;
                }
            }
        }

        // === САМОЕ ВАЖНОЕ: УМНАЯ ПРОВЕРКА ===
        private void ValidateInput()
        {
            string teach = cmbTeacher.Text;
            string roomNum = cmbRoom.Text;

            // Если данные не полные - молчим
            if (string.IsNullOrWhiteSpace(teach) || string.IsNullOrWhiteSpace(roomNum))
            {
                lblValidationStatus.Text = "Укажите преподавателя и аудиторию для проверки.";
                lblValidationStatus.ForeColor = Color.Gray;
                return;
            }

            // Находим объект аудитории
            var roomObj = _allRooms.FirstOrDefault(r => r.Number == roomNum);
            if (roomObj == null) return;

            // Создаем виртуальную задачу для проверки
            // Определяем тип занятия из выпадающего списка
            LessonType type = LessonType.Lecture;
            if (cmbType.Text == "Лабораторная") type = LessonType.Lab;
            else if (cmbType.Text == "Практика") type = LessonType.Practice;

            // Создаем виртуальную задачу для проверки
            var task = new SchedulingTask
            {
                GroupNames = new List<string> { _groupName },
                TeacherName = teach,

                // ВАЖНО: Теперь мы задаем Тип и конкретные флаги, а RequiresComputers вычислится сам
                Type = type,
                RequiresComputersForLabs = (type == LessonType.Lab), // Если Лаба, то нужен комп
                RequiresComputersForPractice = false // Для ручного ввода пока считаем false (или можно добавить чекбокс в форму)
            };
            // СПРАШИВАЕМ МОЗГ
            var result = _evaluator.Evaluate(task, _dayIndex, _pairNumber, roomObj, _currentSchedule);

            if (!result.IsValid)
            {
                // ЖЕСТКИЙ КОНФЛИКТ
                lblValidationStatus.Text = "⛔ КОНФЛИКТ:\n" + string.Join("\n", result.Messages);
                lblValidationStatus.ForeColor = Color.Red;
            }
            else if (result.PenaltyScore > 0)
            {
                // МЯГКОЕ ПРЕДУПРЕЖДЕНИЕ
                lblValidationStatus.Text = $"⚠️ ПРЕДУПРЕЖДЕНИЕ (Штраф {result.PenaltyScore}):\n" + string.Join("\n", result.Messages);
                lblValidationStatus.ForeColor = Color.DarkOrange;
            }
            else
            {
                // ВСЕ ОТЛИЧНО
                lblValidationStatus.Text = "✅ ОТЛИЧНО:\nКонфликтов не обнаружено. Оптимальный выбор.";
                lblValidationStatus.ForeColor = Color.Green;
            }
        }

        private void BtnSave_Click(object sender, EventArgs e)
        {
            if (string.IsNullOrWhiteSpace(cmbSubject.Text)) { MessageBox.Show("Выберите предмет!"); return; }

            SelectedSubject = cmbSubject.Text;
            SelectedTeacher = cmbTeacher.Text;
            SelectedRoom = cmbRoom.Text;
            SelectedType = cmbType.SelectedIndex;
            IsSaved = true;
            this.DialogResult = DialogResult.OK;
            this.Close();
        }

        private void AddLessonForm_Load(object sender, EventArgs e)
        {
            // Оставляем пустым
        }
    }
}