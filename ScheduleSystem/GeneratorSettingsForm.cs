using System;
using System.Drawing;
using System.Windows.Forms;
using ScheduleSystem.Logic;
using ScheduleSystem.Models;

namespace ScheduleSystem
{
    public partial class GeneratorSettingsForm : Form
    {
        private GeneratorSettings _settings;

        private ComboBox cmbMode;
        private CheckBox chkSaturday;
        private CheckBox chkMergeStreams;

        // Ползунки
        private TrackBar tbRoomPriority;
        private TrackBar tbStudentWindow;
        private TrackBar tbTeacherWindow;
        private TrackBar tbLatePair;

        private Button btnStart;
        private ProgressBar progressBar;
        private Label lblStatus;

        public GeneratorSettingsForm(GeneratorSettings settings)
        {
            // Этот метод вызывается из скрытого файла Designer.cs
            InitializeComponent();

            _settings = settings;
            SetupManualUI();
            LoadValues();
        }

        private void SetupManualUI()
        {
            this.Text = "Настройка ИИ-Генератора";
            this.Size = new Size(550, 650);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;

            // Очищаем контролы, созданные дизайнером (если они были), чтобы построить свои
            this.Controls.Clear();

            int y = 10;
            int x = 20;
            int w = 480;

            // Заголовок
            AddLabel("Режим работы:", x, y, true);
            cmbMode = new ComboBox { Location = new Point(x, y + 25), Width = w, DropDownStyle = ComboBoxStyle.DropDownList };
            cmbMode.Items.Add("⚡ Быстрый (Fast)");
            cmbMode.Items.Add("⚖️ Сбалансированный (Balanced)");
            cmbMode.Items.Add("🧠 Умный (Deep AI + Самопроверка)");
            this.Controls.Add(cmbMode);
            y += 60;

            // Галочки
            chkSaturday = new CheckBox { Text = "Учебная суббота", Location = new Point(x, y), AutoSize = true };
            this.Controls.Add(chkSaturday);

            chkMergeStreams = new CheckBox { Text = "Объединять лекции в потоки", Location = new Point(x + 200, y), AutoSize = true };
            this.Controls.Add(chkMergeStreams);
            y += 40;

            // --- ПОЛЗУНКИ ---

            AddLabel("Важность любимых аудиторий (Приоритет):", x, y);
            tbRoomPriority = AddTrackBar(x, y + 20, w);
            y += 70;

            AddLabel("Нетерпимость к окнам у Студентов:", x, y);
            tbStudentWindow = AddTrackBar(x, y + 20, w);
            y += 70;

            AddLabel("Нетерпимость к окнам у Преподавателей:", x, y);
            tbTeacherWindow = AddTrackBar(x, y + 20, w);
            y += 70;

            AddLabel("Нежелательность поздних пар (5-6 пара):", x, y);
            tbLatePair = AddTrackBar(x, y + 20, w);
            y += 80;

            // Кнопка
            btnStart = new Button { Text = "🚀 ЗАПУСТИТЬ АНАЛИЗ И ГЕНЕРАЦИЮ", Location = new Point(x, y), Size = new Size(w, 50), BackColor = Color.LightGreen, Font = new Font("Segoe UI", 10, FontStyle.Bold) };
            btnStart.Click += BtnStart_Click;
            this.Controls.Add(btnStart);
            y += 60;

            // Статус
            lblStatus = new Label { Text = "Готов", Location = new Point(x, y), AutoSize = true, ForeColor = Color.Gray };
            this.Controls.Add(lblStatus);

            progressBar = new ProgressBar { Location = new Point(x, y + 25), Size = new Size(w, 5), Style = ProgressBarStyle.Marquee, Visible = false };
            this.Controls.Add(progressBar);
        }

        private void AddLabel(string text, int x, int y, bool bold = false)
        {
            var lbl = new Label { Text = text, Location = new Point(x, y), AutoSize = true, Font = new Font("Segoe UI", 9, bold ? FontStyle.Bold : FontStyle.Regular) };
            this.Controls.Add(lbl);
        }

        private TrackBar AddTrackBar(int x, int y, int w)
        {
            var tb = new TrackBar { Location = new Point(x, y), Width = w, Minimum = 0, Maximum = 100, TickFrequency = 10 };
            this.Controls.Add(tb);
            return tb;
        }

        private void LoadValues()
        {
            cmbMode.SelectedIndex = (int)_settings.Mode;
            chkSaturday.Checked = _settings.UseSaturday;
            chkMergeStreams.Checked = _settings.MergeStreams;

            tbRoomPriority.Value = _settings.RoomPriorityWeight;
            tbStudentWindow.Value = _settings.StudentWindowPenalty;
            tbTeacherWindow.Value = _settings.TeacherWindowPenalty;
            tbLatePair.Value = _settings.LatePairPenalty;
        }

        private async void BtnStart_Click(object sender, EventArgs e)
        {
            // Сохранение настроек в объект
            _settings.Mode = (GenerationMode)cmbMode.SelectedIndex;
            _settings.UseSaturday = chkSaturday.Checked;
            _settings.MergeStreams = chkMergeStreams.Checked;

            _settings.RoomPriorityWeight = tbRoomPriority.Value;
            _settings.StudentWindowPenalty = tbStudentWindow.Value;
            _settings.TeacherWindowPenalty = tbTeacherWindow.Value;
            _settings.LatePairPenalty = tbLatePair.Value;

            // Блокировка UI
            btnStart.Enabled = false;
            progressBar.Visible = true;
            lblStatus.Text = "Идет умная генерация и самопроверка...";
            lblStatus.ForeColor = Color.Blue;

            try
            {
                var service = new ScheduleGeneratorService(_settings);
                await System.Threading.Tasks.Task.Run(() => service.GenerateAndSave());

                progressBar.Visible = false;
                if (service.GenerationErrors.Count > 0)
                {
                    lblStatus.Text = $"Завершено с замечаниями: {service.GenerationErrors.Count}";
                    lblStatus.ForeColor = Color.OrangeRed;
                    MessageBox.Show("Расписание составлено, но есть замечания (см. список ошибок).", "Готово", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                else
                {
                    lblStatus.Text = "Идеально!";
                    lblStatus.ForeColor = Color.Green;
                    MessageBox.Show("Расписание успешно составлено и проверено!", "Успех", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                this.Close();
            }
            catch (Exception ex)
            {
                lblStatus.Text = "Ошибка";
                MessageBox.Show(ex.ToString());
            }
            finally
            {
                btnStart.Enabled = true;
                progressBar.Visible = false;
            }
        }

        // ВАЖНО: Метод InitializeComponent УДАЛЕН отсюда, так как он есть в Designer.cs.

        // Оставляем только Load, так как дизайнер может ссылаться на него
        private void GeneratorSettingsForm_Load(object sender, EventArgs e) { }
    }
}