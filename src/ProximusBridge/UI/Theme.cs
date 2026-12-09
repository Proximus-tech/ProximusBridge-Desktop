using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace ProximusBridge.UI;

public static class Theme
{
    public static readonly Color BgPrimary = ColorTranslator.FromHtml("#0B1120");
    public static readonly Color BgSurface = ColorTranslator.FromHtml("#151F32");
    public static readonly Color BgElevated = ColorTranslator.FromHtml("#1E293B");
    public static readonly Color BgInput = ColorTranslator.FromHtml("#0F172A");
    public static readonly Color BgSelected = ColorTranslator.FromHtml("#172E42");
    public static readonly Color BorderSubtle = ColorTranslator.FromHtml("#2C3B55");

    public static readonly Color TextPrimary = ColorTranslator.FromHtml("#F8FAFC");
    public static readonly Color TextSecondary = ColorTranslator.FromHtml("#94A3B8");
    public static readonly Color TextMuted = ColorTranslator.FromHtml("#64748B");

    public static readonly Color AccentCyan = ColorTranslator.FromHtml("#38BDF8");
    public static readonly Color AccentEmerald = ColorTranslator.FromHtml("#10B981");
    public static readonly Color AccentRed = ColorTranslator.FromHtml("#EF4444");
    public static readonly Color AccentAmber = ColorTranslator.FromHtml("#F59E0B");
    public static readonly Color BadgeBg = ColorTranslator.FromHtml("#1E3A5F");

    public static Icon LoadAppIcon()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ProximusBridge.app.ico");
            if (stream != null) return new Icon(stream);
        }
        catch { }
        return SystemIcons.Application;
    }

    public static Button CreateButton(string text, Color bg, Color fg, int width = 120, int height = 34, bool bold = false)
    {
        var btn = new Button
        {
            Text = text,
            BackColor = bg,
            ForeColor = fg,
            FlatStyle = FlatStyle.Flat,
            Width = width,
            Height = height,
            Cursor = Cursors.Hand,
            Font = new Font("Segoe UI", 9.5f, bold ? FontStyle.Bold : FontStyle.Regular)
        };
        btn.FlatAppearance.BorderSize = 1;
        btn.FlatAppearance.BorderColor = BorderSubtle;
        btn.FlatAppearance.MouseOverBackColor = ControlPaint.Light(bg, 0.08f);
        return btn;
    }

    public static TextBox CreateTextBox(string placeholder = "")
    {
        return new TextBox
        {
            BackColor = BgInput,
            ForeColor = TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI", 10f),
            PlaceholderText = placeholder
        };
    }

    public static Label CreateLabel(string text, float size = 9.5f, bool bold = false, Color? color = null)
    {
        return new Label
        {
            Text = text,
            ForeColor = color ?? TextSecondary,
            AutoSize = true,
            Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular)
        };
    }

    public static DataGridView CreateStyledGrid()
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            BackgroundColor = BgSurface,
            BorderStyle = BorderStyle.FixedSingle,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            GridColor = BorderSubtle,
            EnableHeadersVisualStyles = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            ReadOnly = true,
            MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            RowTemplate = { Height = 34 }
        };
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = BgElevated,
            ForeColor = TextSecondary,
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            Padding = new Padding(6, 4, 6, 4)
        };
        grid.ColumnHeadersHeight = 34;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = BgSurface,
            ForeColor = TextPrimary,
            SelectionBackColor = BgSelected,
            SelectionForeColor = TextPrimary,
            Font = new Font("Segoe UI", 9.5f),
            Padding = new Padding(6, 2, 6, 2)
        };
        return grid;
    }
}
