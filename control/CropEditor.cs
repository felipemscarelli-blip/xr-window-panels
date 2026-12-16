// Polygon crop editor for camera panels. It covers the main window (so it also shows up in the
// control app's own VR panel): a picture of the camera, the polygon on top, and the buttons.
// Points are kept in 0..1 of the picture as shown (after mirror/flip); the caller converts them.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace XRWindowPanels
{
    class CropEditor : Control
    {
        public const int MaxPoints = 32;
        const int HandleR = 7, EdgeHit = 7, DragStart = 4;

        public event Action Changed;    // points or feather changed (mouse released, button, key)
        public event Action<bool> Done; // true = save, false = cancel
        public event Action WantPicture; // "New picture" clicked
        public event Action WantBigger;  // "Use 3840×2160" clicked
        public event Action WantDetect;  // "Detect wheel" clicked

        Size _camSize = new Size(1280, 720);
        public Size CameraSize { get { return _camSize; } set { _camSize = value; UpdateInfo(); } }

        public readonly List<PointF> Points = new List<PointF>();
        public int Feather { get { return (int)_feather.Value; } set { _feather.Value = Math.Max(0, Math.Min(40, value)); } }

        Bitmap _picture;
        string _message = "";
        readonly Label _title, _hint, _info, _warn;
        readonly RoundButton _bigger;
        readonly NumericUpDown _feather;
        readonly RoundButton _save, _cancel, _rect, _clear, _photo, _undo;
        readonly Stack<List<PointF>> _undoStack = new Stack<List<PointF>>();

        // Turning with the steering wheel
        readonly CheckBox _wheelChk, _invertChk;
        readonly NumericUpDown _range, _delay;
        readonly Label _rangeLabel, _deg, _delayLabel, _ms;
        readonly RoundButton _detect;
        PointF _pivot = new PointF(-1, -1);  // view coordinates, < 0 = polygon center
        bool _dragPivot;
        float _wheelPos;                     // -1..1
        bool _wheelValid;
        float _photoPos = float.NaN;         // wheel when the picture was taken
        string _wheelName, _wheelMsg;        // device name; detect message (null = none)
        bool _viewMirrored;                  // mirror xor flip: turning looks reversed in the picture

        public bool WheelFollow { get { return _wheelChk.Checked; } set { _wheelChk.Checked = value; } }
        public bool WheelInvert { get { return _invertChk.Checked; } set { _invertChk.Checked = value; } }
        public int WheelRange { get { return (int)_range.Value; } set { _range.Value = Math.Max(_range.Minimum, Math.Min(_range.Maximum, value)); } }
        public int WheelDelay { get { return (int)_delay.Value; } set { _delay.Value = Math.Max(_delay.Minimum, Math.Min(_delay.Maximum, value)); } }
        public bool ViewMirrored { set { _viewMirrored = value; } }
        // Center the polygon turns around, view coordinates (x < 0 = not set: polygon center).
        public PointF Pivot { get { return _pivot; } set { _pivot = value; Invalidate(); } }

        // Zoom: wheel over the picture or the buttons. _viewX/_viewY: left/top edge of what is shown, 0..1 of the picture.
        const float MaxZoom = 12f;
        float _zoom = 1f, _viewX, _viewY;
        readonly RoundButton _zoomOut, _zoomFit, _zoomIn;
        bool _panning;
        PointF _grab;  // from the pointer to the dragged point
        Point _panFrom;
        DateTime _lastNudge;
        int _nudged = -1;

        int _drag = -1, _selected = -1, _hover = -1;
        bool _movingAll, _pressed, _moved;
        Point _downAt;
        PointF _lastNorm;
        List<PointF> _before;

        public CropEditor(string title)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Bg;
            Font = new Font("Segoe UI", 9f);
            _title = new Label { Text = title, AutoSize = false, Font = new Font("Segoe UI Semibold", 12f), ForeColor = Theme.Fg };
            _hint = new Label
            {
                AutoSize = false, ForeColor = Theme.Muted, AutoEllipsis = true
            };
            _info = new Label { AutoSize = false, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleRight };
            _warn = new Label { AutoSize = false, ForeColor = Theme.Wait, Visible = false };
            _bigger = new RoundButton { Text = L.T("Use 3840×2160", "Usar 3840×2160"), Visible = false };
            _rect = new RoundButton { Text = L.T("Rectangle", "Retângulo") };
            _clear = new RoundButton { Text = L.T("Start over", "Recomeçar") };
            _undo = new RoundButton { Text = L.T("Undo", "Desfazer") };
            _photo = new RoundButton { Text = L.T("New picture", "Nova foto") };
            _feather = new NumericUpDown { Minimum = 0, Maximum = 40, BorderStyle = BorderStyle.FixedSingle };
            _cancel = new RoundButton { Text = L.T("Cancel", "Cancelar") };
            _save = new RoundButton { Text = L.T("Save", "Salvar"), Style = ButtonStyle.Accent };
            _wheelChk = new CheckBox { Text = L.T("Turn the crop with the wheel", "Girar o recorte com o volante"), ForeColor = Theme.Fg, AutoSize = false };
            _rangeLabel = new Label { Text = L.T("Rotation", "Rotação"), AutoSize = false, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleRight };
            _range = new NumericUpDown { Minimum = 90, Maximum = 3600, Increment = 10, Value = 900, BorderStyle = BorderStyle.FixedSingle };
            _deg = new Label { Text = "°", AutoSize = false, ForeColor = Theme.Muted };
            _invertChk = new CheckBox { Text = L.T("Invert", "Inverter"), ForeColor = Theme.Fg, AutoSize = false };
            _delayLabel = new Label { Text = L.T("Camera delay", "Atraso da câmera"), AutoSize = false, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleRight };
            _delay = new NumericUpDown { Minimum = 0, Maximum = 500, Increment = 10, Value = 80, BorderStyle = BorderStyle.FixedSingle };
            _ms = new Label { Text = "ms", AutoSize = false, ForeColor = Theme.Muted };
            _detect = new RoundButton { Text = L.T("Detect wheel", "Detectar volante") };
            _zoomOut = new RoundButton { Text = "−" };
            _zoomFit = new RoundButton { Text = "100%" };
            _zoomIn = new RoundButton { Text = "+" };
            var featherLabel = new Label { Text = L.T("Soft edge", "Borda suave"), AutoSize = false, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleRight };
            var px = new Label { Text = "px", AutoSize = false, ForeColor = Theme.Muted };
            var tips = new ToolTip();
            tips.SetToolTip(_rect, L.T("A rectangle a little inside the picture, to adjust", "Um retângulo um pouco para dentro da foto, para ajustar"));
            tips.SetToolTip(_clear, L.T("Removes every point (no crop)", "Apaga todos os pontos (sem recorte)"));
            tips.SetToolTip(_photo, L.T("Takes a new picture with the camera", "Tira uma foto nova com a câmera"));
            tips.SetToolTip(_feather, L.T("Fades the edge of the crop over this many camera pixels", "Esmaece a borda do recorte nessa quantidade de pixels da câmera"));
            tips.SetToolTip(_wheelChk, L.T("For a wheel that is not round (GT, formula): the crop turns with the wheel's angle. Take the picture with the wheel straight and drag the ⊕ to the center of the wheel.",
                                           "Para volante que não é redondo (GT, fórmula): o recorte gira com o ângulo do volante. Tire a foto com o volante reto e arraste o ⊕ para o centro do volante."));
            tips.SetToolTip(_range, L.T("The wheel's rotation lock to lock, the same as in the wheel's software (e.g. 900°)", "A rotação do volante de batente a batente, a mesma do software da base (ex.: 900°)"));
            tips.SetToolTip(_invertChk, L.T("Turns the crop the other way (depends on where the camera is)", "Gira o recorte para o outro lado (depende de onde a câmera está)"));
            tips.SetToolTip(_delay, L.T("How far the camera image lags behind the wheel. Turn fast in VR: if the crop turns before the image, raise it; if after, lower it.",
                                        "Quanto a imagem da câmera chega atrasada em relação ao volante. Gire rápido no VR: se o recorte gira antes da imagem, aumente; se depois, diminua."));
            tips.SetToolTip(_detect, L.T("Turn the wheel after clicking: the axis that moves is the one used", "Gire o volante depois de clicar: o eixo que se mexer é o usado"));

            tips.SetToolTip(_zoomOut, L.T("Zoom out", "Diminuir o zoom"));
            tips.SetToolTip(_zoomFit, L.T("Show the whole picture", "Mostrar a foto inteira"));
            tips.SetToolTip(_zoomIn, L.T("Zoom in on the selected point. The mouse wheel zooms where the pointer is.",
                                         "Aproximar no ponto selecionado. A roda do mouse aproxima onde o ponteiro está."));

            _title.SetBounds(16, 10, 610, 26);
            _zoomOut.SetBounds(636, 6, 32, 28);
            _zoomFit.SetBounds(672, 6, 56, 28);
            _zoomIn.SetBounds(732, 6, 32, 28);
            _hint.SetBounds(16, 38, 748, 18);
            _rect.SetBounds(16, 504, 100, 30);
            _clear.SetBounds(122, 504, 100, 30);
            _undo.SetBounds(228, 504, 90, 30);
            _photo.SetBounds(324, 504, 100, 30);
            featherLabel.SetBounds(430, 510, 84, 18);
            _feather.SetBounds(518, 507, 48, 24);
            px.SetBounds(568, 510, 20, 18);
            _info.SetBounds(574, 510, 190, 18);
            _wheelChk.SetBounds(16, 548, 214, 22);
            _rangeLabel.SetBounds(232, 550, 56, 18);
            _range.SetBounds(292, 547, 60, 24);
            _deg.SetBounds(353, 550, 12, 18);
            _invertChk.SetBounds(372, 548, 76, 22);
            _delayLabel.SetBounds(450, 550, 104, 18);
            _delay.SetBounds(558, 547, 50, 24);
            _ms.SetBounds(609, 550, 24, 18);
            _detect.SetBounds(640, 544, 124, 30);
            _warn.SetBounds(16, 592, 392, 36);
            _bigger.SetBounds(414, 594, 132, 32);
            _cancel.SetBounds(560, 594, 100, 32);
            _save.SetBounds(666, 594, 98, 32);
            Controls.AddRange(new Control[] { _title, _hint, _rect, _clear, _undo, _photo, featherLabel, _feather, px, _info, _warn, _bigger, _cancel, _save,
                                              _wheelChk, _rangeLabel, _range, _deg, _invertChk, _delayLabel, _delay, _ms, _detect,
                                              _zoomOut, _zoomFit, _zoomIn });
            tips.SetToolTip(_bigger, L.T("The camera's 4K format (30 fps): the crop gets 3× more detail", "O formato 4K da câmera (30 fps): o recorte ganha 3× mais detalhe"));
            _bigger.Click += delegate { if (WantBigger != null) WantBigger(); };

            _rect.Click += delegate
            {
                Remember();
                Points.Clear();
                Points.AddRange(new[] { new PointF(0.1f, 0.1f), new PointF(0.9f, 0.1f), new PointF(0.9f, 0.9f), new PointF(0.1f, 0.9f) });
                _selected = -1;
                Fire();
            };
            _zoomOut.Click += delegate { ZoomAt(ButtonCenter(), 1 / 1.6f); Focus(); };
            _zoomIn.Click += delegate { ZoomAt(ButtonCenter(), 1.6f); Focus(); };
            _zoomFit.Click += delegate { SetZoom(1, 0, 0); Focus(); };
            SetZoom(1, 0, 0);
            _clear.Click += delegate { Remember(); Points.Clear(); _selected = -1; Fire(); };
            _undo.Click += delegate { Undo(); };
            _photo.Click += delegate { if (WantPicture != null) WantPicture(); };
            _feather.ValueChanged += delegate { Fire(); };
            _wheelChk.CheckedChanged += delegate
            {
                if (_wheelChk.Checked && _pivot.X < 0 && Points.Count >= 3) _pivot = Centroid();  // start at the polygon's center
                UpdateWheelControls();
                Fire();
            };
            _range.ValueChanged += delegate { Fire(); };
            _invertChk.CheckedChanged += delegate { Fire(); };
            _delay.ValueChanged += delegate { Fire(); };
            _detect.Click += delegate { if (WantDetect != null) WantDetect(); };
            UpdateWheelControls();
            _cancel.Click += delegate { if (Done != null) Done(false); };
            _save.Click += delegate { if (Done != null) Done(true); };
            UpdateInfo();
        }

        public void SetPoints(IEnumerable<PointF> pts)
        {
            Points.Clear();
            Points.AddRange(pts.Take(MaxPoints));
            _undoStack.Clear();
            _selected = -1;
            UpdateInfo();
            Invalidate();
        }

        // picture = null shows the message instead (loading or error). The editor owns the bitmap.
        public void SetPicture(Bitmap picture, string message)
        {
            if (_picture != null) _picture.Dispose();
            _picture = picture;
            _message = message ?? "";
            Invalidate();
        }

        public bool HasPicture { get { return _picture != null; } }

        void UpdateWheelControls()
        {
            bool on = _wheelChk.Checked;
            _range.Enabled = _invertChk.Enabled = _delay.Enabled = on;
            _rangeLabel.Enabled = _deg.Enabled = _delayLabel.Enabled = _ms.Enabled = on;
            Invalidate();
        }

        PointF Centroid()
        {
            if (Points.Count == 0) return new PointF(0.5f, 0.5f);
            return new PointF(Points.Average(p => p.X), Points.Average(p => p.Y));
        }

        PointF PivotOrCenter() { return _pivot.X >= 0 ? _pivot : Centroid(); }

        // Current wheel reading (live preview). Repaints only when the angle changes visibly.
        public void SetWheel(float pos, bool valid)
        {
            bool repaint = valid != _wheelValid || Math.Abs((pos - _wheelPos) * WheelRange * 0.5f) > 0.3f;
            _wheelPos = pos;
            _wheelValid = valid;
            if (repaint && _wheelChk.Checked) Invalidate();
        }

        // Wheel used (null = none found) and a message from "Detect wheel" (null = none).
        public void SetWheelDevice(string name, string message)
        {
            _wheelName = name;
            _wheelMsg = message;
            Invalidate();
        }

        // The wheel reading when the picture now shown was taken (the polygon is drawn for a straight wheel).
        public void SetPhotoWheel(float pos, bool valid) { _photoPos = valid ? pos : float.NaN; Invalidate(); }

        // Wheel angle in degrees as the layer turns the crop (positive = clockwise in the camera image).
        float WheelDegrees(float pos) { return pos * WheelRange * 0.5f * (WheelInvert ? -1 : 1); }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _picture != null) { _picture.Dispose(); _picture = null; }
            base.Dispose(disposing);
        }

        // Where the picture is shown: as big as fits, keeping the camera's shape (16:9 when unknown).
        Rectangle Frame()
        {
            var box = new Rectangle(16, 62, ClientSize.Width - 32, 432);
            float aspect = _picture != null ? (float)_picture.Width / Math.Max(1, _picture.Height) : 16f / 9f;
            int w = box.Width, h = (int)Math.Round(w / aspect);
            if (h > box.Height) { h = box.Height; w = (int)Math.Round(h * aspect); }
            return new Rectangle(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
        }

        // Where the whole picture would be: the frame, or bigger than it when zoomed in.
        RectangleF Area()
        {
            var f = Frame();
            float w = f.Width * _zoom, h = f.Height * _zoom;
            return new RectangleF(f.X - _viewX * w, f.Y - _viewY * h, w, h);
        }

        void SetZoom(float zoom, float viewX, float viewY)
        {
            _zoom = Math.Max(1f, Math.Min(MaxZoom, zoom));
            if (_zoom < 1.02f) _zoom = 1f;
            float max = 1 - 1 / _zoom;
            _viewX = Math.Max(0, Math.Min(max, viewX));
            _viewY = Math.Max(0, Math.Min(max, viewY));
            _zoomFit.Text = Math.Round(_zoom * 100) + "%";
            _zoomOut.Enabled = _zoomFit.Enabled = _zoom > 1f;
            _zoomIn.Enabled = _zoom < MaxZoom;
            _hint.Text = _zoom > 1f
                ? L.T("Drag the picture to move around · drag a point, or select it and use the arrow keys (1 camera pixel, Shift = 10)",
                      "Arraste a foto para andar por ela · arraste um ponto, ou selecione e use as setas (1 pixel da câmera, Shift = 10)")
                : L.T("Click to add points · drag a point to move it · click a line to insert · right-click deletes · drag inside moves it all · wheel zooms",
                      "Clique põe ponto · arraste um ponto para mover · clique na linha insere · botão direito apaga · arraste por dentro move tudo · roda dá zoom");
            Invalidate();
        }

        // Zooms keeping the picture under the screen point where it is.
        void ZoomAt(PointF at, float factor)
        {
            var f = Frame();
            float fx = (at.X - f.X) / f.Width, fy = (at.Y - f.Y) / f.Height;  // 0..1 of the frame
            float nx = _viewX + fx / _zoom, ny = _viewY + fy / _zoom;           // the picture there
            float z = Math.Max(1f, Math.Min(MaxZoom, _zoom * factor));
            SetZoom(z, nx - fx / z, ny - fy / z);
        }

        // The buttons zoom on the selected point (brought to the middle), else on the middle of the view.
        PointF ButtonCenter()
        {
            var f = Frame();
            if (_selected >= 0 && _selected < Points.Count)
            {
                float half = 0.5f / _zoom;
                SetZoom(_zoom, Points[_selected].X - half, Points[_selected].Y - half);
                return ToScreen(Points[_selected]);
            }
            return new PointF(f.X + f.Width / 2f, f.Y + f.Height / 2f);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_pressed || _dragPivot || _panning || !Frame().Contains(e.Location)) return;
            ZoomAt(e.Location, (float)Math.Pow(1.25, e.Delta / 120.0));
        }

        PointF ToScreen(PointF n) { var a = Area(); return new PointF(a.X + n.X * a.Width, a.Y + n.Y * a.Height); }
        PointF ToNorm(Point s)
        {
            var a = Area();
            return new PointF(Math.Max(0f, Math.Min(1f, (s.X - a.X) / a.Width)), Math.Max(0f, Math.Min(1f, (s.Y - a.Y) / a.Height)));
        }
        // Points outside what is shown (zoomed in) can't be grabbed.
        bool InView(Point s) { return _zoom <= 1f || Frame().Contains(s); }

        int HitHandle(Point s)
        {
            if (!InView(s)) return -1;
            for (int i = Points.Count - 1; i >= 0; i--)
            {
                var p = ToScreen(Points[i]);
                if ((p.X - s.X) * (p.X - s.X) + (p.Y - s.Y) * (p.Y - s.Y) <= (HandleR + 3) * (HandleR + 3)) return i;
            }
            return -1;
        }

        // Index to insert at when s is on an edge (the edge from point i-1 to point i), else -1.
        int HitEdge(Point s)
        {
            if (Points.Count < 2) return -1;
            int n = Points.Count, edges = n >= 3 ? n : 1;
            for (int k = 0; k < edges; k++)
            {
                PointF a = ToScreen(Points[k]), b = ToScreen(Points[(k + 1) % n]);
                float dx = b.X - a.X, dy = b.Y - a.Y, len2 = dx * dx + dy * dy;
                if (len2 < 1) continue;
                float t = Math.Max(0, Math.Min(1, ((s.X - a.X) * dx + (s.Y - a.Y) * dy) / len2));
                float px = a.X + dx * t - s.X, py = a.Y + dy * t - s.Y;
                if (px * px + py * py <= EdgeHit * EdgeHit) return k + 1;
            }
            return -1;
        }

        bool Inside(PointF n)
        {
            if (Points.Count < 3) return false;
            bool inside = false;
            for (int i = 0, j = Points.Count - 1; i < Points.Count; j = i++)
            {
                PointF a = Points[i], b = Points[j];
                if (((a.Y > n.Y) != (b.Y > n.Y)) && (n.X < (b.X - a.X) * (n.Y - a.Y) / (b.Y - a.Y) + a.X)) inside = !inside;
            }
            return inside;
        }

        void Remember()
        {
            _undoStack.Push(new List<PointF>(Points));
            while (_undoStack.Count > 50) { var keep = _undoStack.Reverse().Skip(1).ToList(); _undoStack.Clear(); foreach (var k in keep) _undoStack.Push(k); }
        }

        void Undo()
        {
            if (_undoStack.Count == 0) return;
            _nudged = -1;
            Points.Clear();
            Points.AddRange(_undoStack.Pop());
            _selected = -1;
            Fire();
        }

        void Fire()
        {
            UpdateInfo();
            Invalidate();
            if (Changed != null) Changed();
        }

        void UpdateInfo()
        {
            _undo.Enabled = _undoStack.Count > 0;
            int pw = _camSize.Width, ph = _camSize.Height;
            if (Points.Count >= 3)
            {
                pw = (int)Math.Round((Points.Max(p => p.X) - Points.Min(p => p.X)) * _camSize.Width);
                ph = (int)Math.Round((Points.Max(p => p.Y) - Points.Min(p => p.Y)) * _camSize.Height);
            }
            string size = pw + "×" + ph + " px";
            if (Points.Count == 0) _info.Text = L.T("No crop", "Sem recorte") + " · " + size;
            else if (Points.Count < 3) _info.Text = L.T("Add at least 3 points", "Ponha pelo menos 3 pontos");
            else _info.Text = string.Format(L.T("{0} points", "{0} pontos"), Points.Count) + (Points.Count >= MaxPoints ? L.T(" (max.)", " (máx.)") : "") + " · " + size;
            // A small crop of a small format has few pixels: it looks soft in VR.
            bool few = Points.Count >= 3 && pw < 640 && _camSize.Width < 3840;
            _warn.Visible = few;
            _bigger.Visible = few;
            if (few)
                _warn.Text = string.Format(L.T("The crop uses only {0}×{1} camera pixels, so it looks soft in VR. A bigger camera format gives it more detail.",
                                               "O recorte usa só {0}×{1} pixels da câmera, por isso fica pouco nítido no VR. Um formato maior da câmera dá mais detalhe."), pw, ph);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button == MouseButtons.Middle && _zoom > 1f && Frame().Contains(e.Location)) { _panning = true; _panFrom = e.Location; return; }
            if (!Frame().Contains(e.Location) && HitHandle(e.Location) < 0) return;
            if (e.Button == MouseButtons.Left && HitPivot(e.Location))
            {
                _dragPivot = true;
                return;
            }
            int h = HitHandle(e.Location);
            if (e.Button == MouseButtons.Right)
            {
                if (h >= 0) { Remember(); Points.RemoveAt(h); _selected = -1; _hover = -1; Fire(); }
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            _before = new List<PointF>(Points);
            _pressed = true; _moved = false; _movingAll = false;
            _downAt = e.Location;
            _lastNorm = ToNorm(e.Location);
            _grab = h >= 0 ? new PointF(Points[h].X - _lastNorm.X, Points[h].Y - _lastNorm.Y) : PointF.Empty;
            if (h >= 0) { _drag = h; _selected = h; Invalidate(); return; }
            int edge = HitEdge(e.Location);
            if (edge >= 0 && Points.Count < MaxPoints)
            {
                Points.Insert(edge, _lastNorm);
                _drag = edge; _selected = edge; _moved = true;
                Invalidate();
            }
        }

        bool HitPivot(Point s)
        {
            if (!_wheelChk.Checked || Points.Count < 3 || !InView(s)) return false;
            var c = ToScreen(PivotOrCenter());
            return (c.X - s.X) * (c.X - s.X) + (c.Y - s.Y) * (c.Y - s.Y) <= 12 * 12;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_panning)
            {
                var a = Area();
                SetZoom(_zoom, _viewX - (e.X - _panFrom.X) / a.Width, _viewY - (e.Y - _panFrom.Y) / a.Height);
                _panFrom = e.Location;
                Cursor = Cursors.SizeAll;
                return;
            }
            if (_dragPivot) { _pivot = ToNorm(e.Location); Invalidate(); return; }
            if (!_pressed)
            {
                if (HitPivot(e.Location)) { Cursor = Cursors.SizeAll; return; }
                int h = HitHandle(e.Location);
                if (h != _hover) { _hover = h; Invalidate(); }
                Cursor = h >= 0 ? Cursors.SizeAll : HitEdge(e.Location) >= 0 ? Cursors.Cross
                       : _zoom <= 1f && Inside(ToNorm(e.Location)) && Frame().Contains(e.Location) ? Cursors.Hand : Frame().Contains(e.Location) ? Cursors.Cross : Cursors.Default;
                return;
            }
            var n = ToNorm(e.Location);
            if (!_moved && Math.Abs(e.X - _downAt.X) + Math.Abs(e.Y - _downAt.Y) < DragStart) return;
            if (_drag >= 0)
            {
                // Keeps the distance to the pointer: grabbing a point off its center doesn't make it jump.
                Points[_drag] = new PointF(Math.Max(0f, Math.Min(1f, n.X + _grab.X)), Math.Max(0f, Math.Min(1f, n.Y + _grab.Y)));
                _moved = true;
                Invalidate();
                return;
            }
            if (_zoom > 1f) { _panning = true; _pressed = false; _panFrom = _downAt; return; }  // zoomed in: dragging moves the view
            if (!_moved) _movingAll = Inside(_lastNorm);
            _moved = true;
            if (_movingAll)
            {
                // Move the whole polygon, kept inside the picture.
                float dx = n.X - _lastNorm.X, dy = n.Y - _lastNorm.Y;
                dx = Math.Max(dx, -Points.Min(p => p.X)); dx = Math.Min(dx, 1 - Points.Max(p => p.X));
                dy = Math.Max(dy, -Points.Min(p => p.Y)); dy = Math.Min(dy, 1 - Points.Max(p => p.Y));
                for (int i = 0; i < Points.Count; i++) Points[i] = new PointF(Points[i].X + dx, Points[i].Y + dy);
                if (_pivot.X >= 0) _pivot = new PointF(Math.Max(0, Math.Min(1, _pivot.X + dx)), Math.Max(0, Math.Min(1, _pivot.Y + dy)));
                _lastNorm = new PointF(_lastNorm.X + dx, _lastNorm.Y + dy);
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_panning) { _panning = false; Cursor = Cursors.Default; return; }
            if (_dragPivot && e.Button == MouseButtons.Left) { _dragPivot = false; Fire(); return; }
            if (!_pressed || e.Button != MouseButtons.Left) return;
            _pressed = false;
            bool changed = false;
            if (_moved && (_drag >= 0 || _movingAll)) changed = true;
            else if (!_moved && _drag < 0 && Frame().Contains(e.Location) && Points.Count < MaxPoints)
            {
                Points.Add(ToNorm(e.Location));  // plain click: a new point after the last one
                _selected = Points.Count - 1;
                changed = true;
            }
            _drag = -1; _movingAll = false;
            if (changed)
            {
                _undoStack.Push(_before);
                Fire();
            }
            else Invalidate();
        }

        protected override bool IsInputKey(Keys k) { return k == Keys.Delete || k == Keys.Back || base.IsInputKey(k); }

        protected override bool ProcessCmdKey(ref Message msg, Keys k)
        {
            if (k == Keys.Escape) { if (Done != null) Done(false); return true; }
            if (k == (Keys.Control | Keys.Z)) { Undo(); return true; }
            var arrow = k & Keys.KeyCode;
            if (Focused && (k & ~(Keys.KeyCode | Keys.Shift)) == 0 && (arrow == Keys.Left || arrow == Keys.Right || arrow == Keys.Up || arrow == Keys.Down))
            {
                int step = (k & Keys.Shift) != 0 ? 10 : 1;
                Nudge(arrow == Keys.Left ? -step : arrow == Keys.Right ? step : 0, arrow == Keys.Up ? -step : arrow == Keys.Down ? step : 0);
                return true;
            }
            return base.ProcessCmdKey(ref msg, k);
        }

        // Moves the selected point by whole camera pixels. A run of key presses is one undo step.
        void Nudge(int dx, int dy)
        {
            if (_selected < 0 || _selected >= Points.Count || _pressed) return;
            if (_nudged != _selected || (DateTime.UtcNow - _lastNudge).TotalSeconds > 1.5) Remember();
            _nudged = _selected;
            _lastNudge = DateTime.UtcNow;
            var p = Points[_selected];
            Points[_selected] = new PointF(Math.Max(0f, Math.Min(1f, p.X + dx / (float)_camSize.Width)), Math.Max(0f, Math.Min(1f, p.Y + dy / (float)_camSize.Height)));
            Fire();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if ((e.KeyCode == Keys.Delete || e.KeyCode == Keys.Back) && Points.Count > 0)
            {
                Remember();
                int i = _selected >= 0 && _selected < Points.Count ? _selected : Points.Count - 1;
                Points.RemoveAt(i);
                _selected = -1;
                Fire();
            }
        }

        // The polygon as the layer turns it right now (dashed) and the center it turns around.
        void PaintWheel(Graphics g, PointF[] pts)
        {
            var c = ToScreen(PivotOrCenter());
            float deg = _wheelValid ? WheelDegrees(_wheelPos) : 0;
            if (_viewMirrored) deg = -deg;  // the picture is mirrored: the turn looks reversed
            if (Math.Abs(deg) > 0.5f)
            {
                double rad = deg * Math.PI / 180, cs = Math.Cos(rad), sn = Math.Sin(rad);
                var turned = pts.Select(q => new PointF((float)(c.X + (q.X - c.X) * cs - (q.Y - c.Y) * sn),
                                                        (float)(c.Y + (q.X - c.X) * sn + (q.Y - c.Y) * cs))).ToArray();
                using (var pen = new Pen(Color.FromArgb(230, 255, 200, 60), 2f) { DashStyle = DashStyle.Dash, LineJoin = LineJoin.Round })
                    g.DrawPolygon(pen, turned);
            }
            using (var outer = new Pen(Color.Black, 4f))
            using (var inner = new Pen(Color.FromArgb(255, 200, 60), 2f))
            {
                const float r = 9;
                foreach (var pen in new[] { outer, inner })
                {
                    g.DrawEllipse(pen, c.X - r, c.Y - r, r * 2, r * 2);
                    g.DrawLine(pen, c.X - r - 5, c.Y, c.X + r + 5, c.Y);
                    g.DrawLine(pen, c.X, c.Y - r - 5, c.X, c.Y + r + 5);
                }
            }
        }

        // Top left of the picture: which wheel, its angle now, and what to do.
        void PaintWheelStatus(Graphics g, Rectangle a)
        {
            string text;
            Color color = Color.FromArgb(235, 235, 235);
            if (_wheelMsg != null) { text = _wheelMsg; color = Color.FromArgb(255, 200, 60); }
            else if (_wheelName == null) { text = L.T("No wheel found: click Detect wheel and turn it", "Nenhum volante encontrado: clique em Detectar volante e gire"); color = Color.FromArgb(255, 200, 60); }
            else if (!_wheelValid) text = _wheelName + L.T(" · turn the wheel a little", " · gire um pouco o volante");
            else
            {
                float shown = _wheelPos * WheelRange * 0.5f;
                text = _wheelName + " · " + (shown >= 0 ? "+" : "") + shown.ToString("0") + "°";
                if (!float.IsNaN(_photoPos) && Math.Abs(_photoPos * WheelRange * 0.5f) > 3)
                {
                    text += string.Format(L.T(" · the picture was taken with the wheel turned ({0:+0;-0}°): straighten it and take a new picture",
                                              " · a foto foi tirada com o volante virado ({0:+0;-0}°): endireite e tire uma nova foto"), _photoPos * WheelRange * 0.5f);
                    color = Color.FromArgb(255, 200, 60);
                }
            }
            using (var f = new Font("Segoe UI", 9.5f))
            using (var brush = new SolidBrush(color))
            {
                // GDI+ text: GDI (TextRenderer) loses its colors over the translucent box.
                var old = g.TextRenderingHint;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                var size = g.MeasureString(text, f, a.Width - 24);
                var r = new RectangleF(a.X + 6, a.Y + 6, Math.Min(a.Width - 12, size.Width + 12), size.Height + 8);
                using (var bg = new SolidBrush(Color.FromArgb(210, 0, 0, 0))) g.FillRectangle(bg, r);
                g.DrawString(text, f, brush, new RectangleF(r.X + 6, r.Y + 4, r.Width - 10, r.Height - 6));
                g.TextRenderingHint = old;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            var a = Frame();
            if (_zoom > 1f) g.SetClip(a);  // points and lines outside the view stay out
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Color.FromArgb(40, 40, 40))) g.FillRectangle(bg, a);
            if (_picture != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                var src = new RectangleF(_viewX * _picture.Width, _viewY * _picture.Height, _picture.Width / _zoom, _picture.Height / _zoom);
                g.DrawImage(_picture, a, src, GraphicsUnit.Pixel);
            }
            if (_message.Length > 0)
            {
                using (var f = new Font("Segoe UI", 10.5f))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    var r = _picture == null ? a : new Rectangle(a.X, a.Bottom - 40, a.Width, 40);
                    if (_picture != null) using (var dim = new SolidBrush(Color.FromArgb(170, 0, 0, 0))) g.FillRectangle(dim, r);
                    TextRenderer.DrawText(g, _message, f, r, Color.FromArgb(230, 230, 230), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                }
            }
            if (Points.Count == 0) { if (_wheelChk.Checked) PaintWheelStatus(g, a); return; }
            var pts = Points.Select(ToScreen).ToArray();
            if (pts.Length >= 3)
            {
                // Darken what will be cut away.
                using (var path = new GraphicsPath(FillMode.Alternate))
                using (var dim = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
                {
                    path.AddRectangle(a);
                    path.AddPolygon(pts);
                    g.FillPath(dim, path);
                }
            }
            using (var outer = new Pen(Color.White, 3.5f))
            using (var inner = new Pen(Theme.Accent, 1.8f))
            {
                outer.LineJoin = inner.LineJoin = LineJoin.Round;
                if (pts.Length >= 3) { g.DrawPolygon(outer, pts); g.DrawPolygon(inner, pts); }
                else if (pts.Length == 2) { g.DrawLine(outer, pts[0], pts[1]); g.DrawLine(inner, pts[0], pts[1]); }
            }
            if (_wheelChk.Checked && pts.Length >= 3) PaintWheel(g, pts);
            for (int i = 0; i < pts.Length; i++)
            {
                float r = i == _hover || i == _drag ? HandleR + 2 : HandleR;
                var rc = new RectangleF(pts[i].X - r, pts[i].Y - r, r * 2, r * 2);
                using (var fill = new SolidBrush(i == _selected ? Theme.Accent : Color.White))
                using (var pen = new Pen(i == _selected ? Color.White : Theme.Accent, 2f))
                {
                    g.FillEllipse(fill, rc);
                    g.DrawEllipse(pen, rc);
                }
            }
            if (_wheelChk.Checked) PaintWheelStatus(g, a);  // last: above the darkened outside
        }
    }
}
