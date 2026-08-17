global using System.Drawing;
global using System.Windows.Forms;
using System.Drawing.Drawing2D;

namespace PeekHoursIndicator;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new IndicatorForm());
    }
}

/// <summary>
/// Круглый индикатор поверх всех окон.
/// Зелёный — вне пиковых часов, красный — в пиковые часы.
/// Пиковые часы заданы в UTC (см. peak hours.txt): 01:00–04:00 и 06:00–10:00.
/// </summary>
internal sealed class IndicatorForm : Form
{
    // Пиковые диапазоны часов в UTC, полуинтервалы [Start, End).
    private static readonly (int Start, int End)[] PeakRanges =
    {
        (1, 4),   // 01:00 – 04:00 UTC
        (6, 10),  // 06:00 – 10:00 UTC
    };

    private const double DiameterCm = 1.0; // диаметр кружка, см

    private readonly System.Windows.Forms.Timer _timer;
    private Color _color = Color.Green;
    private bool _dragging;
    private Point _dragOffset;

    internal IndicatorForm()
    {
        // Реальный физический размер 1 см с учётом DPI монитора.
        int diameterPx = (int)Math.Round(DiameterCm * DeviceDpi / 2.54);

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(24, 24);
        Size = new Size(diameterPx, diameterPx);
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Color.Magenta;       // ключевой цвет прозрачности
        TransparencyKey = Color.Magenta; // углы квадрата становятся прозрачными
        DoubleBuffered = true;
        ResizeRedraw = true;

        // Клиппинг по эллипсу: окно становится идеально круглым,
        // даже если система добавит окну невидимые границы.
        int d = Math.Min(ClientSize.Width, ClientSize.Height);
        using var circlePath = new GraphicsPath();
        circlePath.AddEllipse(0, 0, d, d);
        Region = new Region(circlePath);

        // Правый клик — выход (окно без рамки и без значка в панели задач).
        var exitMenu = new ContextMenuStrip();
        exitMenu.Items.Add("Выход", null, (_, _) => Close());
        ContextMenuStrip = exitMenu;

        _timer = new System.Windows.Forms.Timer { Interval = 60000 };
        _timer.Tick += (_, _) => UpdateColor();
        _timer.Start();
        UpdateColor();
    }

    private void UpdateColor()
    {
        // Текущий час берём в UTC — пиковые диапазоны заданы в UTC,
        // сравнение выполняется без перевода локального времени.
        int hourUtc = DateTime.UtcNow.Hour;
        bool isPeak = Array.Exists(PeakRanges, r => hourUtc >= r.Start && hourUtc < r.End);
        _color = isPeak ? Color.Red : Color.Green;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(_color);
        int d = Math.Min(ClientSize.Width, ClientSize.Height);
        var circle = new Rectangle(1, 1, d - 2, d - 2);
        e.Graphics.FillEllipse(brush, circle);
    }

    // Перетаскивание кружка левой кнопкой мыши.
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            _dragging = true;
            _dragOffset = e.Location;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
            Location = new Point(Location.X + e.X - _dragOffset.X, Location.Y + e.Y - _dragOffset.Y);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragging = false;
    }
}
