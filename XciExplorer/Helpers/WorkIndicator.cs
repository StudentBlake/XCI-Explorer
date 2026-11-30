using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace XciExplorer.Helpers;

/// <summary>
/// A ring that turns at the right end of a status bar while work runs in the
/// background. It is drawn by hand instead of being an item in the bar, so it
/// stays in the corner whatever the bar is showing, and it moves on a timer, so
/// it keeps turning while the user thread waits for a worker. Leave room for it
/// on the right of the label so long text does not run underneath.
/// </summary>
public sealed class WorkIndicator : IDisposable
{
    private const int Segments = 12;

    /// <summary>Width the bar should keep free at its right end, in plain scale.</summary>
    public const int Reserve = 24;

    private readonly StatusStrip _bar;
    private readonly Timer _timer = new() { Interval = 70 };
    private bool _running;
    private int _head;

    public WorkIndicator(StatusStrip bar)
    {
        _bar = bar ?? throw new ArgumentNullException(nameof(bar));
        _bar.Paint += Draw;
        _bar.Disposed += (_, _) => Dispose();
        _timer.Tick += (_, _) =>
        {
            _head = (_head + 1) % Segments;
            _bar.Invalidate();
        };
    }

    /// <summary>True while the ring is showing.</summary>
    public bool Running => _running;

    /// <summary>Shows the ring and starts it turning.</summary>
    public void Start()
    {
        _head = 0;
        _running = true;
        if (!_timer.Enabled)
        {
            _timer.Start();
        }

        _bar.Invalidate();
    }

    /// <summary>Stops the ring and clears the corner.</summary>
    public void Stop()
    {
        _timer.Stop();
        _running = false;
        _bar.Invalidate();
    }

    private void Draw(object? sender, PaintEventArgs e)
    {
        if (!_running)
        {
            return;
        }

        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float scale = _bar.DeviceDpi / 96f;
        int grip = _bar.SizingGrip ? (int)(13 * scale) : 0;
        float span = 16f * scale;
        float x = _bar.Width - grip - (Reserve * scale / 2f);
        float y = _bar.Height / 2f;
        float inner = span / 2f - 3f * scale;
        float outer = span / 2f;

        using var pen = new Pen(SystemColors.ControlText, 2f * scale)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };

        for (int i = 0; i < Segments; i++)
        {
            // The newest segment is brightest, so the ring reads as turning.
            int age = (_head - i + Segments) % Segments;
            pen.Color = Color.FromArgb(255 - age * 180 / Segments, SystemColors.ControlText);

            double angle = Math.Tau * i / Segments;
            g.DrawLine(
                pen,
                x + (float)Math.Cos(angle) * inner, y + (float)Math.Sin(angle) * inner,
                x + (float)Math.Cos(angle) * outer, y + (float)Math.Sin(angle) * outer);
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
    }
}
