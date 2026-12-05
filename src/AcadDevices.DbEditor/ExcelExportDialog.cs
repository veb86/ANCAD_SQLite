using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace AcadDevices.DbEditor
{
    internal sealed class ExcelExportDialog : Form
    {
        internal ExcelExportDialog(SpreadsheetExportResult report, string summary, EditorTheme theme)
        {
            Text = "Отчёт Excel сохранён";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ClientSize = new Size(540, 228);
            var open = new Button { Text = "Открыть файл", AutoSize = true, DialogResult = DialogResult.OK };
            var close = new Button { Text = "Закрыть", AutoSize = true, DialogResult = DialogResult.Cancel };
            AcceptButton = open;
            CancelButton = close;
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            buttons.Controls.AddRange(new Control[] { open, close });
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Padding = new Padding(12) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { Text = summary, AutoSize = true }, 0, 0);
            layout.Controls.Add(new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                Text = string.Join(Environment.NewLine, new[] { report.OutputFilePath }.Concat(report.Warnings))
            }, 0, 1);
            layout.Controls.Add(buttons, 0, 2);
            Controls.Add(layout);
            theme.ApplyControls(this, open);
        }
    }
}
