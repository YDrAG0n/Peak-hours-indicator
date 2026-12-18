global using System.Drawing;
global using System.Windows.Forms;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace PeekHoursIndicator;

internal static class Program
{
    private const string ConfigFileName = "peak-hours.json";

    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();

        PeakSchedule schedule;
        string configPath = Path.Combine(AppContext.BaseDirectory, ConfigFileName);
        try
        {
            schedule = PeakSchedule.Load(configPath);
        }
        catch (InvalidDataException ex)
        {
            Environment.ExitCode = 1;
            MessageBox.Show(
                $"Не удалось загрузить настройки пиковых часов.\n\n{ex.Message}",
                "Индикатор пиковых часов",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return;
        }

        Application.Run(new IndicatorForm(schedule));
    }
}

/// <summary>
/// Круглый индикатор поверх всех окон.
/// Зелёный — вне пиковых часов, красный — в пиковые часы.
/// Пиковые часы заданы в UTC в peak-hours.json и не действуют по выходным.
/// При наведении показывает диапазон текущего интервала и время до его окончания.
/// </summary>
internal sealed class IndicatorForm : Form
{
    private const double DiameterCm = 1.0; // диаметр кружка, см

    private readonly PeakSchedule _schedule;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly ToolTip _toolTip;
    private Color _color = Color.Green;
    private string _hintText = string.Empty;
    private bool _dragging;
    private Point _dragOffset;

    internal IndicatorForm(PeakSchedule schedule)
    {
        _schedule = schedule;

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

        _toolTip = new ToolTip
        {
            InitialDelay = 300,
            ReshowDelay = 100,
            AutoPopDelay = int.MaxValue,
            ShowAlways = true,
        };

        // Проверяем состояние чаще, чтобы цвет и подсказка менялись
        // сразу после перехода на следующий интервал.
        _timer = new System.Windows.Forms.Timer { Interval = 1000 };
        _timer.Tick += (_, _) => UpdateState();
        _timer.Start();
        UpdateState();
    }

    private void UpdateState()
    {
        IndicatorState state = _schedule.GetState(DateTime.UtcNow);

        Color color = state.Interval.IsPeak ? Color.Red : Color.Green;
        if (_color != color)
        {
            _color = color;
            Invalidate();
        }

        string hint = FormatHint(state);
        if (_hintText != hint)
        {
            _hintText = hint;
            _toolTip.SetToolTip(this, hint);
        }
    }

    internal static string FormatHint(IndicatorState state)
    {
        TimeInterval interval = state.Interval;
        string kind = interval.IsPeak ? "Пиковые часы" : "Вне пиковых часов";

        // Длинный зелёный интервал захватывает выходные, поэтому для него
        // показываем дни недели — иначе диапазон 10:00–01:00 вводил бы в заблуждение.
        string range = interval.EndUtc - interval.StartUtc >= TimeSpan.FromDays(1)
            ? $"{FormatDay(interval.StartUtc.DayOfWeek)} {FormatClock(interval.StartUtc)} – " +
              $"{FormatDay(interval.EndUtc.DayOfWeek)} {FormatClock(interval.EndUtc)} UTC"
            : $"{FormatClock(interval.StartUtc)}–{FormatClock(interval.EndUtc)} UTC";

        string remaining = $"{state.RemainingMinutes / 60:00}:{state.RemainingMinutes % 60:00}";
        return $"{kind}: {range}\nОсталось: {remaining}";
    }

    private static string FormatClock(DateTime value) =>
        value.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static string FormatDay(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "пн",
        DayOfWeek.Tuesday => "вт",
        DayOfWeek.Wednesday => "ср",
        DayOfWeek.Thursday => "чт",
        DayOfWeek.Friday => "пт",
        DayOfWeek.Saturday => "сб",
        DayOfWeek.Sunday => "вс",
        _ => string.Empty,
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _toolTip.Dispose();
        }

        base.Dispose(disposing);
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
            _toolTip.Hide(this);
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
