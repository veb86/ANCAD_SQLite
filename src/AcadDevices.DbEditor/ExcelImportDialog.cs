using System;
using System.Drawing;
using System.Windows.Forms;
using AcadDevices.Core;

namespace AcadDevices.DbEditor
{
    internal sealed class ExcelImportDialog : Form
    {
        private readonly Func<string, ExcelImportReport> preview;
        private readonly EditorTheme theme;
        private readonly Button apply = new Button { Text = "Сохранить в базу", AutoSize = true, DialogResult = DialogResult.OK };
        private readonly ComboBox sheets = new ComboBox
        {
            Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Лист Excel"
        };
        private readonly Label summary = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 9, 0, 5) };
        private readonly TextBox details = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            AccessibleName = "Ошибки импорта"
        };

        internal ExcelImportDialog(string target, string[] names, Func<string, ExcelImportReport> preview, EditorTheme theme)
        {
            this.preview = preview;
            this.theme = theme;
            Text = "Предпросмотр импорта";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ClientSize = new Size(540, 300);
            MinimumSize = new Size(450, 260);
            var cancel = new Button { Text = "Отмена", AutoSize = true, DialogResult = DialogResult.Cancel };
            AcceptButton = apply;
            CancelButton = cancel;

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            buttons.Controls.AddRange(new Control[] { apply, cancel });
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 5, ColumnCount = 1, Padding = new Padding(12) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { Text = $"Таблица «{target}». Выберите лист Excel.", AutoSize = true }, 0, 0);
            layout.Controls.Add(sheets, 0, 1);
            layout.Controls.Add(summary, 0, 2);
            layout.Controls.Add(details, 0, 3);
            layout.Controls.Add(buttons, 0, 4);
            Controls.Add(layout);

            theme.ApplyControls(this, apply);
            sheets.Items.AddRange(names);
            sheets.SelectedIndexChanged += (sender, args) => UpdatePreview();
            if (names.Length == 0)
                UpdatePreview();
            else
                sheets.SelectedIndex = Math.Max(0, Array.FindIndex(names,
                    name => string.Equals(name, target, StringComparison.OrdinalIgnoreCase)));
        }

        internal ExcelImportReport Report { get; private set; }

        private void UpdatePreview()
        {
            apply.Enabled = false;
            Report = null;
            details.ForeColor = theme.Error;
            summary.Text = "Импорт недоступен";
            if (!(sheets.SelectedItem is string sheet))
            {
                details.Text = "В книге нет видимых листов.";
                return;
            }

            try
            {
                Report = preview(sheet);
                var report = Report;
                summary.Text = $"Будет добавлено: {report.Added}. Будет обновлено: {report.Updated}.";
                apply.Enabled = report.Success && report.Added + report.Updated > 0;
                details.ForeColor = report.Success ? theme.Text : theme.Error;
                details.Text = report.Success ? "Ошибок нет." : string.Join(Environment.NewLine, report.Errors);
            }
            catch (Exception error)
            {
                details.Text = error.Message;
            }
        }
    }
}
