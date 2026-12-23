using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using CodexBarWin.Core.Models;
using FontAwesome.Sharp;

namespace CodexBarWin.Tray;

internal sealed class PopupForm : Form
{
    private const int W = 300;
    private const int Pad = 16;
    private readonly Action _onRefresh;
    private readonly Action? _onRenewClaude;
    private readonly Action? _onRenewGemini;
    private readonly Font _header = new("Segoe UI", 14.5f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font _pill = new("Segoe UI", 11f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _body = new("Segoe UI", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _percent = new("Segoe UI", 12.5f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font _meta = new("Segoe UI", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly IconButton _refresh;
    private readonly Button _renew;
    private readonly Button _renewGemini;
    private readonly ToolTip _tips = new();
    private IReadOnlyList<UsageSnapshot> _snapshots = Array.Empty<UsageSnapshot>();
    private bool _refreshing = true;
    private bool _initialOpen;
    private string _updated = "Loading usage…";
    private DateTime _hiddenAt = DateTime.MinValue;
    private Rectangle _workArea;

    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle |= 0x80; return p; }
    }

    public PopupForm(Action onRefresh, Action? onRenewClaude = null, Action? onRenewGemini = null)
    {
        _onRefresh = onRefresh;
        _onRenewClaude = onRenewClaude;
        _onRenewGemini = onRenewGemini;
        Theme.RefreshWindowsTheme();
        AutoScaleMode = AutoScaleMode.None;
        Text = "TokenTray";
        AccessibleName = "TokenTray usage popup";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Opacity = 1;
        ClientSize = new Size(W, 240);
        DoubleBuffered = true;
        _refresh = new IconButton
        {
            IconChar = IconChar.ArrowsRotate,
            IconSize = 18,
            Bounds = new Rectangle(W - Pad - 24, 12, 24, 24),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.Transparent,
            TabStop = true,
            AccessibleName = "Refresh usage",
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false
        };
        _refresh.FlatAppearance.BorderSize = 0;
        _refresh.Click += (_, _) => { if (!_refreshing) _onRefresh(); };
        _tips.SetToolTip(_refresh, "Refresh usage");
        Controls.Add(_refresh);
        _renew = new Button
        {
            Text = "Open Claude Code to renew login",
            Font = _body,
            FlatStyle = FlatStyle.Flat,
            Visible = false,
            TabStop = true,
            AccessibleName = "Open Claude Code to renew the Claude login",
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false
        };
        _renew.Click += (_, _) => _onRenewClaude?.Invoke();
        _tips.SetToolTip(_renew, "Opens Claude Code in a terminal so it can renew its own login. Close the terminal when usage shows again.");
        Controls.Add(_renew);
        _renewGemini = new Button
        {
            Text = "Open Antigravity CLI to sign in",
            Font = _body,
            FlatStyle = FlatStyle.Flat,
            Visible = false,
            TabStop = true,
            AccessibleName = "Open Antigravity CLI to sign in for Gemini usage",
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false
        };
        _renewGemini.Click += (_, _) => _onRenewGemini?.Invoke();
        _tips.SetToolTip(_renewGemini, "Opens Antigravity CLI (agy) in a terminal so you can sign in. Refresh once signed in.");
        Controls.Add(_renewGemini);
        ApplyTheme();
    }

    internal static Color ProviderAccent(string providerId) => providerId switch
    {
        "codex" => Theme.IsLight ? TrayIconRenderer.CodexColor : Color.FromArgb(229, 231, 235),
        "claude" => TrayIconRenderer.ClaudeColor,
        "gemini" => TrayIconRenderer.GeminiColor,
        _ => Theme.Accent
    };

    private void ApplyTheme()
    {
        BackColor = Theme.IsLight ? Color.FromArgb(249, 250, 252) : Color.FromArgb(28, 31, 40);
        _refresh.IconColor = Theme.TextFaint;
        _refresh.FlatAppearance.MouseOverBackColor = Theme.IsLight ? Color.FromArgb(235, 238, 243) : Color.FromArgb(45, 49, 60);
        _renew.BackColor = Theme.IsLight ? Color.FromArgb(240, 242, 246) : Color.FromArgb(40, 44, 55);
        _renew.ForeColor = Theme.Text;
        _renew.FlatAppearance.BorderColor = TrayIconRenderer.ClaudeColor;
        _renew.FlatAppearance.MouseOverBackColor = Theme.IsLight ? Color.FromArgb(230, 233, 239) : Color.FromArgb(52, 57, 70);
        _renewGemini.BackColor = _renew.BackColor;
        _renewGemini.ForeColor = Theme.Text;
        _renewGemini.FlatAppearance.BorderColor = TrayIconRenderer.GeminiColor;
        _renewGemini.FlatAppearance.MouseOverBackColor = _renew.FlatAppearance.MouseOverBackColor;
        Invalidate();
    }
    internal void PreviewTheme(bool light) { Theme.Preview(light); ApplyTheme(); }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg is 0x001A or 0x031A) { Theme.RefreshWindowsTheme(); ApplyTheme(); }
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); MeasureAndResize(); }
    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); _hiddenAt = DateTime.UtcNow; Hide(); }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Hide(); return true; }
        if (keyData == Keys.F5) { if (!_refreshing) _onRefresh(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    public void OpenWhenReady() => _initialOpen = true;
    public void ToggleNearTray()
    {
        if (Visible) { Hide(); return; }
        if ((DateTime.UtcNow - _hiddenAt).TotalMilliseconds < 300) return;
        ShowNearTray();
    }
    public void ShowNearTray()
    {
        Theme.RefreshWindowsTheme(); ApplyTheme();
        _workArea = Screen.FromPoint(Cursor.Position).WorkingArea;
        MeasureAndResize();
        Location = PopupPlacement.BottomRight(_workArea, Size);
        Show(); Activate();
    }
    public void SetRefreshing(bool refreshing)
    {
        _refreshing = refreshing;
        _refresh.Enabled = !refreshing;
        _tips.SetToolTip(_refresh, refreshing ? "Refreshing usage…" : "Refresh usage");
        Invalidate();
    }
    public void Render(IReadOnlyList<UsageSnapshot> snapshots, bool refreshing = false)
    {
        _snapshots = snapshots;
        SetRefreshing(refreshing);
        _updated = UsagePresentation.Footer(snapshots, DateTime.Now.ToString("HH:mm"));
        if (IsHandleCreated) MeasureAndResize();
        Invalidate();
        if (_initialOpen) { _initialOpen = false; ShowNearTray(); }
    }

    private void MeasureAndResize()
    {
        using var g = CreateGraphics();
        ClientSize = new Size(W, LayoutContent(g, false));
        using var path = Rounded(new RectangleF(0, 0, Width, Height), 13);
        var old = Region; Region = new Region(path); old?.Dispose();
        if (Visible && !_workArea.IsEmpty) Location = PopupPlacement.BottomRight(_workArea, Size);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var border = new Pen(Theme.IsLight ? Color.FromArgb(225, 228, 234) : Color.FromArgb(60, 66, 82), 1);
        using var path = Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), 13);
        g.DrawPath(border, path);
        LayoutContent(g, true);
    }

    private int LayoutContent(Graphics g, bool draw)
    {
        int y = 15;
        bool renew = false;
        bool renewGemini = false;
        bool anyResets = false;
        if (_snapshots.Count == 0)
        {
            if (draw) TextAt(g, _refreshing ? "Loading usage…" : "No usage available", _body, new(Pad, y + 8, W - Pad * 2 - 28, 22), Theme.TextDim);
            else { _renew.Visible = false; _renewGemini.Visible = false; }
            return 68;
        }
        for (int i = 0; i < _snapshots.Count; i++)
        {
            var s = _snapshots[i];
            Color color = ProviderAccent(s.ProviderId);
            if (i > 0)
            {
                if (draw) { using var p = new Pen(Theme.IsLight ? Color.FromArgb(228, 231, 238) : Color.FromArgb(47, 53, 69)); g.DrawLine(p, Pad, y, W - Pad, y); }
                y += 10;
            }
            int headerMaxRight = i == 0 ? W - Pad - 30 : W - Pad;
            if (draw) DrawHeader(g, s, color, Pad, y, headerMaxRight);
            y += 23;

            if (s.Status == ProviderStatus.Ok && s.Meters.Count > 0)
            {
                foreach (var m in s.Meters)
                {
                    var reset = s.Resets.FirstOrDefault(r => r.Label == m.Label);
                    if (reset != null) anyResets = true;
                    if (draw) DrawMeterRow(g, y, ShortWindowLabel(m.Label), m.Limit > 0 ? m.Fraction : double.NaN, reset, color);
                    y += 22;
                }
                if (!string.IsNullOrEmpty(s.Message))
                {
                    int h = Math.Min(64, TextRenderer.MeasureText(s.Message, _meta, new Size(W - Pad * 2, 0), TextFormatFlags.WordBreak).Height);
                    if (draw) TextAt(g, s.Message, _meta, new(Pad, y + 2, W - Pad * 2, h), Theme.Warn, TextFormatFlags.WordBreak);
                    y += h + 5;
                }
            }
            else
            {
                string message = s.Message ?? s.Status.ToString();
                int h = Math.Min(76, TextRenderer.MeasureText(message, _body, new Size(W - Pad * 2, 0), TextFormatFlags.WordBreak).Height);
                if (draw) TextAt(g, message, _body, new(Pad, y, W - Pad * 2, h), Theme.StatusColor(s.Status), TextFormatFlags.WordBreak);
                y += h + 6;
                if (_onRenewClaude != null && ClaudeRenewal.Applies(s) && !renew)
                {
                    // Controls are placed only in the measure pass, never while painting.
                    if (!draw) _renew.Bounds = new Rectangle(Pad, y, W - Pad * 2, 30);
                    renew = true;
                    y += 34;
                }
                else if (_onRenewGemini != null && GeminiRenewal.Applies(s) && !renewGemini)
                {
                    if (!draw) _renewGemini.Bounds = new Rectangle(Pad, y, W - Pad * 2, 30);
                    renewGemini = true;
                    y += 34;
                }
            }
            if (i < _snapshots.Count - 1) y += 8;
        }
        if (!draw) { _renew.Visible = renew; _renewGemini.Visible = renewGemini; }
        y += 6;
        if (draw)
        {
            string leftFooter = _refreshing ? "Refreshing…" : _updated;
            int rightWidth = anyResets ? 72 : 0;
            TextAt(g, leftFooter, _meta, new(Pad, y, W - Pad * 2 - rightWidth, 18), Theme.TextFaint);
            if (anyResets)
            {
                TextAt(g, "Reset timers", _meta, new(W - Pad - rightWidth, y, rightWidth, 18), Theme.TextFaint, TextFormatFlags.Right);
            }
        }
        return y + 26;
    }

    private void DrawHeader(Graphics g, UsageSnapshot s, Color dotColor, int x, int y, int maxRight)
    {
        using (var dot = new SolidBrush(dotColor))
        {
            g.FillEllipse(dot, x, y + 6, 8, 8);
        }
        int nameX = x + 14;
        int nameWidth = TextRenderer.MeasureText(s.DisplayName, _header, Size.Empty, TextFormatFlags.NoPadding).Width;
        int availableName = Math.Max(0, maxRight - nameX);
        TextAt(g, s.DisplayName, _header, new(nameX, y, availableName, 20), Theme.Text);
        if (string.IsNullOrWhiteSpace(s.Plan)) return;
        int pillX = nameX + Math.Min(nameWidth, availableName) + 7;
        int pillTextWidth = TextRenderer.MeasureText(s.Plan, _pill, Size.Empty, TextFormatFlags.NoPadding).Width;
        int pillWidth = pillTextWidth + 10;
        if (pillX + pillWidth > maxRight) return;
        var pillRect = new RectangleF(pillX, y + 2, pillWidth, 16);
        using (var path = Rounded(pillRect, 4))
        using (var fill = new SolidBrush(Theme.IsLight ? Color.FromArgb(235, 237, 244) : Color.FromArgb(42, 47, 66)))
        {
            g.FillPath(fill, path);
        }
        TextAt(g, s.Plan, _pill, new(pillX, y + 2, pillWidth, 16), Theme.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private void DrawMeterRow(Graphics g, int y, string label, double fraction, ResetWindow? reset, Color color)
    {
        const int labelX = Pad;
        const int labelW = 28;
        const int barX = 48;
        const int barW = 136;
        const int barH = 7;
        const int pctX = 188;
        const int pctW = 38;
        const int resetX = 228;
        const int resetW = W - Pad - resetX;

        TextAt(g, label, _body, new(labelX, y + 1, labelW, 19), Theme.TextDim);

        var trackRect = new RectangleF(barX, y + 7, barW, barH);
        using (var trackPath = Rounded(trackRect, barH / 2f))
        using (var trackBrush = new SolidBrush(Theme.IsLight ? Color.FromArgb(228, 230, 235) : Color.FromArgb(52, 58, 75)))
        {
            g.FillPath(trackBrush, trackPath);
            double value = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0;
            if (value > 0)
            {
                float fillW = Math.Max(barH, (float)(barW * value));
                var saved = g.Save();
                g.SetClip(trackPath, CombineMode.Intersect);
                using var fillPath = Rounded(new RectangleF(trackRect.X, trackRect.Y, Math.Min(barW, fillW), barH), barH / 2f);
                using var fillBrush = new SolidBrush(color);
                g.FillPath(fillBrush, fillPath);
                g.Restore(saved);
            }
        }

        TextAt(g, FormatFraction(fraction), _percent, new(pctX, y + 1, pctW, 19), Theme.Text, TextFormatFlags.Right);
        string resetText = reset == null ? "—" : Theme.Humanize(reset.TimeUntilReset);
        TextAt(g, resetText, _meta, new(resetX, y + 2, resetW, 18), Theme.TextFaint, TextFormatFlags.Right);
    }

    internal static string ShortWindowLabel(string label)
    {
        if (label.StartsWith("Session", StringComparison.OrdinalIgnoreCase) || label.Contains("5h", StringComparison.OrdinalIgnoreCase)) return "5h";
        if (label.StartsWith("Weekly", StringComparison.OrdinalIgnoreCase)) return "7d";
        if (label.StartsWith("Hourly", StringComparison.OrdinalIgnoreCase)) return "1h";
        if (label.StartsWith("Daily", StringComparison.OrdinalIgnoreCase)) return "24h";
        return label;
    }

    internal static string FormatFraction(double fraction) => double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1).ToString("P0") : "—";
    private static void TextAt(Graphics g, string text, Font font, Rectangle rect, Color color, TextFormatFlags flags = TextFormatFlags.Default)
        => TextRenderer.DrawText(g, text, font, rect, color, flags | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath(); float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        p.AddArc(r.Left, r.Top, d, d, 180, 90); p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p;
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { _header.Dispose(); _pill.Dispose(); _body.Dispose(); _percent.Dispose(); _meta.Dispose(); _tips.Dispose(); }
        base.Dispose(disposing);
    }
}
