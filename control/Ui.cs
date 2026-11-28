// XR Window Panels - owner-drawn controls for the Windows 11 style look (light, Fluent-like).
// Plain WinForms + GDI+, no extra dependencies. Sizes scale with the control font, so the
// look holds at other DPI settings.

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace XRWindowPanels
{
    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(243, 243, 243);
        public static readonly Color Side = Color.FromArgb(235, 235, 235);
        public static readonly Color Card = Color.FromArgb(251, 251, 251);
        public static readonly Color Line = Color.FromArgb(224, 224, 224);
        public static readonly Color Fg = Color.FromArgb(27, 27, 27);
        public static readonly Color Muted = Color.FromArgb(102, 107, 115);
        public static readonly Color Disabled = Color.FromArgb(165, 165, 165);
        public static readonly Color Accent = Color.FromArgb(0, 103, 192);
        public static readonly Color AccentHover = Color.FromArgb(25, 117, 197);
        public static readonly Color AccentDown = Color.FromArgb(0, 84, 158);
        public static readonly Color Ok = Color.FromArgb(15, 123, 15);
        public static readonly Color OkBg = Color.FromArgb(223, 246, 221);
        public static readonly Color Wait = Color.FromArgb(157, 93, 0);
        public static readonly Color WaitBg = Color.FromArgb(255, 241, 214);
        public static readonly Color OffBg = Color.FromArgb(230, 230, 230);
        public static readonly Color Btn = Color.FromArgb(253, 253, 253);
        public static readonly Color BtnHover = Color.FromArgb(246, 246, 246);
        public static readonly Color BtnDown = Color.FromArgb(236, 236, 236);
        public static readonly Color BtnLine = Color.FromArgb(214, 214, 214);
        public static readonly Color Input = Color.White;
        public static readonly Color InputLine = Color.FromArgb(208, 208, 208);
        public static readonly Color SegBg = Color.FromArgb(236, 236, 236);
        public static readonly Color ToggleLine = Color.FromArgb(138, 138, 138);
        public static readonly Color Coffee = Color.FromArgb(255, 221, 0);
        public static readonly Color CoffeeHover = Color.FromArgb(255, 229, 64);
        public static readonly Color CoffeeLine = Color.FromArgb(230, 196, 0);

        public const string IconFont = "Segoe MDL2 Assets";

        // 1.0 at Segoe UI 9pt / 96 dpi.
        public static float Scale(Control c) { return c.Font.Height / 15f; }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Fill(Graphics g, RectangleF r, float radius, Color fill, Color line)
        {
            using (var path = Round(r, radius))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                if (line != Color.Empty) using (var pen = new Pen(line)) g.DrawPath(pen, path);
            }
        }

        public static void Smooth(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        }

        public static Color ParentBack(Control c)
        {
            return c.Parent != null ? c.Parent.BackColor : Bg;
        }
    }

    // Base for fully owner-drawn controls.
    class Painted : Control
    {
        public Painted()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected override void OnPaintBackground(PaintEventArgs e) { e.Graphics.Clear(Theme.ParentBack(this)); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    }

    // ------------------------------------------------------------------ Buttons
    enum ButtonStyle { Normal, Accent, Ghost, Coffee, Swatch }

    class RoundButton : Button
    {
        bool _hover, _down;
        ButtonStyle _style;
        Color _swatch = Color.Black;

        public ButtonStyle Style { get { return _style; } set { _style = value; Invalidate(); } }
        public Color SwatchColor { get { return _swatch; } set { _swatch = value; Invalidate(); } }
        public string IconGlyph;  // optional Segoe MDL2 Assets glyph drawn instead of the text

        public RoundButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = _down = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _down = false; Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.ParentBack(this));
            Theme.Smooth(g);
            float s = Theme.Scale(this);
            Color fill, line, fore;
            switch (_style)
            {
                case ButtonStyle.Accent:
                    fill = _down ? Theme.AccentDown : (_hover ? Theme.AccentHover : Theme.Accent);
                    line = fill; fore = Color.White; break;
                case ButtonStyle.Ghost:
                    fill = _down ? Theme.BtnDown : (_hover ? Theme.BtnHover : Theme.ParentBack(this));
                    line = _hover ? Theme.BtnLine : Color.Empty; fore = Theme.Fg; break;
                case ButtonStyle.Coffee:
                    fill = _down ? Theme.CoffeeLine : (_hover ? Theme.CoffeeHover : Theme.Coffee);
                    line = Theme.CoffeeLine; fore = Color.Black; break;
                case ButtonStyle.Swatch:
                    fill = _swatch; line = Theme.InputLine; fore = Color.Empty; break;
                default:
                    fill = _down ? Theme.BtnDown : (_hover ? Theme.BtnHover : Theme.Btn);
                    line = Theme.BtnLine; fore = Theme.Fg; break;
            }
            if (!Enabled)
            {
                if (_style != ButtonStyle.Swatch) { fill = Theme.BtnDown; line = Theme.Line; }
                fore = Theme.Disabled;
            }
            Theme.Fill(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 5 * s, fill, line);
            if (_style == ButtonStyle.Swatch) return;

            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            if (!string.IsNullOrEmpty(IconGlyph))
            {
                using (var f = new Font(Theme.IconFont, Font.SizeInPoints))
                    TextRenderer.DrawText(g, IconGlyph, f, ClientRectangle, fore, flags);
                return;
            }
            var rc = ClientRectangle;
            rc.Inflate(-(int)(4 * s), 0);
            TextRenderer.DrawText(g, Text, Font, rc, fore, flags);
        }
    }

    // Hold-to-repeat button (position controls).
    class RepeatButton : RoundButton
    {
        readonly Timer _timer = new Timer();
        public event EventHandler Step;

        public RepeatButton()
        {
            _timer.Tick += delegate { _timer.Interval = 60; Fire(); };
        }
        void Fire() { if (Step != null) Step(this, EventArgs.Empty); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Fire();
            _timer.Interval = 400;
            _timer.Start();
        }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _timer.Stop(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _timer.Stop(); }
        protected override void Dispose(bool disposing) { if (disposing) _timer.Dispose(); base.Dispose(disposing); }
    }

    // ------------------------------------------------------------------ Toggle switch (a CheckBox underneath)
    class Toggle : CheckBox
    {
        bool _hover;

        public Toggle()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            AutoSize = false;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.ParentBack(this));
            Theme.Smooth(g);
            float s = Theme.Scale(this);
            float tw = 36 * s, th = 18 * s;
            var track = new RectangleF(0.5f, (Height - th) / 2f, tw, th);
            bool on = Checked;
            Color fill = on ? (Enabled ? (_hover ? Theme.AccentHover : Theme.Accent) : Theme.Disabled) : Color.White;
            Color line = on ? fill : (Enabled ? Theme.ToggleLine : Theme.Disabled);
            Theme.Fill(g, track, th / 2, fill, line);

            float k = (on ? 14 : 12) * s;
            float kx = on ? track.Right - k - 3 * s : track.X + 3 * s + (_hover ? 0.5f * s : 0);
            using (var b = new SolidBrush(on ? Color.White : (Enabled ? Color.FromArgb(93, 93, 93) : Theme.Disabled)))
                g.FillEllipse(b, kx, track.Y + (th - k) / 2f, k, k);

            var rc = new Rectangle((int)(tw + 9 * s), 0, Width - (int)(tw + 9 * s), Height);
            TextRenderer.DrawText(g, Text, Font, rc, Enabled ? Theme.Fg : Theme.Disabled,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }

    // ------------------------------------------------------------------ Segmented control
    class Segmented : Painted
    {
        string[] _items = new string[0];
        int _sel = -1;
        public event EventHandler SelectedIndexChanged;

        public Segmented() { Cursor = Cursors.Hand; }

        public string[] Items { get { return _items; } set { _items = value; Invalidate(); } }

        public int SelectedIndex
        {
            get { return _sel; }
            set
            {
                if (value == _sel) return;
                _sel = value;
                Invalidate();
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        int[] SegmentWidths()
        {
            float s = Theme.Scale(this);
            var w = new int[_items.Length];
            for (int i = 0; i < _items.Length; i++)
                w[i] = TextRenderer.MeasureText(_items[i], Font).Width + (int)(16 * s);
            return w;
        }

        public int PreferredWidth()
        {
            int total = (int)(4 * Theme.Scale(this));
            foreach (int w in SegmentWidths()) total += w;
            return total;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!Enabled || e.Button != MouseButtons.Left) return;
            int x = (int)(2 * Theme.Scale(this));
            var w = SegmentWidths();
            for (int i = 0; i < w.Length; i++)
            {
                if (e.X >= x && e.X < x + w[i]) { SelectedIndex = i; return; }
                x += w[i];
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Smooth(g);
            float s = Theme.Scale(this);
            var w = SegmentWidths();
            int total = PreferredWidth();
            Theme.Fill(g, new RectangleF(0.5f, 0.5f, total - 1, Height - 1.5f), 6 * s, Theme.SegBg, Theme.Line);
            float x = 2 * s;
            for (int i = 0; i < w.Length; i++)
            {
                var r = new RectangleF(x, 2 * s, w[i], Height - 4 * s - 1);
                bool on = i == _sel;
                if (on) Theme.Fill(g, r, 4 * s, Color.White, Enabled ? Theme.BtnLine : Theme.Line);
                Color fore = !Enabled ? Theme.Disabled : (on ? Theme.Fg : Theme.Muted);
                using (var f = on ? new Font(Font, FontStyle.Bold) : new Font(Font, FontStyle.Regular))
                    TextRenderer.DrawText(g, _items[i], f, Rectangle.Round(r), fore,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                x += w[i];
            }
        }
    }

    // ------------------------------------------------------------------ Slider
    class FlatSlider : Painted
    {
        int _min, _max = 100, _value;
        bool _drag;
        public event EventHandler ValueChanged;

        public FlatSlider()
        {
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
        }

        public int Minimum { get { return _min; } set { _min = value; Value = _value; Invalidate(); } }
        public int Maximum { get { return _max; } set { _max = value; Value = _value; Invalidate(); } }
        public int Value
        {
            get { return _value; }
            set
            {
                int v = Math.Max(_min, Math.Min(_max, value));
                if (v == _value) return;
                _value = v;
                Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        float KnobR { get { return 7 * Theme.Scale(this); } }

        void SetFromX(int x)
        {
            float r = KnobR, w = Width - 2 * r;
            if (w <= 0 || _max <= _min) return;
            Value = _min + (int)Math.Round((x - r) / w * (_max - _min));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!Enabled || e.Button != MouseButtons.Left) return;
            Focus();
            _drag = true;
            SetFromX(e.X);
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (_drag) SetFromX(e.X); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _drag = false; }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left) Value--;
            else if (e.KeyCode == Keys.Right) Value++;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Smooth(g);
            float s = Theme.Scale(this), r = KnobR, cy = Height / 2f;
            float x0 = r, x1 = Width - r;
            float t = _max > _min ? (float)(_value - _min) / (_max - _min) : 0;
            float kx = x0 + (x1 - x0) * t;
            Color acc = Enabled ? Theme.Accent : Theme.Disabled;
            Theme.Fill(g, new RectangleF(x0, cy - 2 * s, x1 - x0, 4 * s), 2 * s, Color.FromArgb(200, 200, 200), Color.Empty);
            if (kx > x0) Theme.Fill(g, new RectangleF(x0, cy - 2 * s, kx - x0, 4 * s), 2 * s, acc, Color.Empty);
            using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, kx - r, cy - r, 2 * r, 2 * r);
            using (var p = new Pen(Theme.BtnLine)) g.DrawEllipse(p, kx - r, cy - r, 2 * r, 2 * r);
            float ir = r * (_drag ? 0.62f : 0.5f);
            using (var b = new SolidBrush(acc)) g.FillEllipse(b, kx - ir, cy - ir, 2 * ir, 2 * ir);
        }
    }

    // ------------------------------------------------------------------ Card (rounded group with a caption)
    class Card : Panel
    {
        public string Caption = "";

        public Card()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.ParentBack(this));
            Theme.Smooth(g);
            float s = Theme.Scale(this);
            Theme.Fill(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 8 * s, Theme.Card, Theme.Line);
            if (Caption.Length > 0)
                using (var f = new Font(Font.FontFamily, Font.SizeInPoints * 0.85f, FontStyle.Bold))
                    TextRenderer.DrawText(g, Caption.ToUpperInvariant(), f, new Point((int)(12 * s), (int)(10 * s)), Theme.Muted);
        }
    }

    // ------------------------------------------------------------------ Rounded text field
    class RoundField : Painted
    {
        public readonly TextBox Box = new TextBox();

        public RoundField()
        {
            Box.BorderStyle = BorderStyle.None;
            Box.BackColor = Theme.Input;
            Box.ForeColor = Theme.Fg;
            Controls.Add(Box);
            Box.GotFocus += delegate { Invalidate(); };
            Box.LostFocus += delegate { Invalidate(); };
            Cursor = Cursors.IBeam;
        }

        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Box.Font = Font; LayoutBox(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutBox(); }
        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Box.BackColor = Enabled ? Theme.Input : Theme.BtnDown;
        }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Box.Focus(); }

        void LayoutBox()
        {
            int pad = (int)(8 * Theme.Scale(this));
            Box.SetBounds(pad, (Height - Box.Height) / 2, Width - 2 * pad, Box.Height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Smooth(g);
            float s = Theme.Scale(this);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Theme.Fill(g, r, 5 * s, Enabled ? Theme.Input : Theme.BtnDown, Theme.InputLine);
            if (Box.Focused)
                using (var p = new Pen(Theme.Accent, 2 * s))
                    g.DrawLine(p, r.X + 4 * s, r.Bottom - s, r.Right - 4 * s, r.Bottom - s);
        }
    }

    // ------------------------------------------------------------------ Status chip
    enum ChipKind { Ok, Wait, Off }

    class Chip : Painted
    {
        ChipKind _kind;
        public ChipKind Kind { get { return _kind; } set { _kind = value; Invalidate(); } }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            using (var f = new Font(Font, FontStyle.Bold))
                Width = TextRenderer.MeasureText(Text, f).Width + (int)(18 * Theme.Scale(this));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Smooth(g);
            Color bg = _kind == ChipKind.Ok ? Theme.OkBg : (_kind == ChipKind.Wait ? Theme.WaitBg : Theme.OffBg);
            Color fg = _kind == ChipKind.Ok ? Theme.Ok : (_kind == ChipKind.Wait ? Theme.Wait : Theme.Muted);
            Theme.Fill(g, new RectangleF(0, 0, Width - 1, Height - 1), (Height - 1) / 2f, bg, Color.Empty);
            using (var f = new Font(Font, FontStyle.Bold))
                TextRenderer.DrawText(g, Text, f, ClientRectangle, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    // ------------------------------------------------------------------ Panel list (sidebar)
    enum DotKind { Ok, Wait, Idle, Off }

    class PanelRow
    {
        public string Name, Detail;
        public DotKind Dot;
    }

    class PanelList : ListBox
    {
        public Func<object, PanelRow> Describe;

        public PanelList()
        {
            DrawMode = DrawMode.OwnerDrawFixed;
            BorderStyle = BorderStyle.None;
            IntegralHeight = false;
            SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            ItemHeight = Font.Height * 2 + (int)(14 * Theme.Scale(this));
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= Items.Count) return;
            var g = e.Graphics;
            float s = Theme.Scale(this);
            using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, e.Bounds);
            Theme.Smooth(g);
            bool sel = (e.State & DrawItemState.Selected) != 0;
            var r = new RectangleF(e.Bounds.X + 0.5f, e.Bounds.Y + 2 * s, e.Bounds.Width - 1.5f, e.Bounds.Height - 4 * s);
            if (sel)
            {
                Theme.Fill(g, r, 6 * s, Color.White, Theme.Line);
                Theme.Fill(g, new RectangleF(r.X + 1, r.Y + r.Height * 0.25f, 3 * s, r.Height * 0.5f), 1.5f * s, Theme.Accent, Color.Empty);
            }

            var row = Describe != null ? Describe(Items[e.Index]) : new PanelRow { Name = Items[e.Index].ToString(), Detail = "" };
            float d = 8 * s, dx = r.X + 12 * s, dy = r.Y + (r.Height - d) / 2;
            switch (row.Dot)
            {
                case DotKind.Ok: using (var b = new SolidBrush(Theme.Ok)) g.FillEllipse(b, dx, dy, d, d); break;
                case DotKind.Wait: using (var b = new SolidBrush(Color.FromArgb(232, 160, 0))) g.FillEllipse(b, dx, dy, d, d); break;
                case DotKind.Idle: using (var b = new SolidBrush(Theme.Muted)) g.FillEllipse(b, dx, dy, d, d); break;
                default: using (var p = new Pen(Theme.Muted, 1.5f * s)) g.DrawEllipse(p, dx, dy, d, d); break;
            }

            int tx = (int)(dx + d + 9 * s), tw = (int)(r.Right - tx - 6 * s);
            int lh = Font.Height;
            int ty = (int)(r.Y + (r.Height - 2 * lh) / 2);
            using (var f = new Font(Font, FontStyle.Bold))
                TextRenderer.DrawText(g, row.Name, f, new Rectangle(tx, ty, tw, lh), Theme.Fg,
                    TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            using (var f = new Font(Font.FontFamily, Font.SizeInPoints * 0.9f))
                TextRenderer.DrawText(g, row.Detail, f, new Rectangle(tx, ty + lh, tw, lh), Theme.Muted,
                    TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }
}
