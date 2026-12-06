using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CamLink
{
    class FocusEventArgs : EventArgs
    {
        public readonly double U;
        public readonly double V;

        public FocusEventArgs(double u, double v)
        {
            U = u;
            V = v;
        }
    }

    class VideoPanel : Control
    {
        readonly object _lock = new object();
        Bitmap _image;
        string _message = "Sin conexión";

        public event EventHandler<FocusEventArgs> FocusClicked;

        public VideoPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                    | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Color.Black;
            Cursor = Cursors.Cross;
        }

        public bool HasImage
        {
            get { lock (_lock) { return _image != null; } }
        }

        public void SetImage(Bitmap image)
        {
            if (IsDisposed)
            {
                if (image != null) image.Dispose();
                return;
            }
            lock (_lock)
            {
                Bitmap old = _image;
                _image = image;
                if (old != null) old.Dispose();
            }
            InvalidateAsync();
        }

        public void SetMessage(string message)
        {
            lock (_lock) { _message = message; }
            InvalidateAsync();
        }

        public Bitmap Snapshot()
        {
            lock (_lock)
            {
                if (_image == null) return null;
                return new Bitmap(_image);
            }
        }

        void InvalidateAsync()
        {
            try
            {
                if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(Invalidate));
            }
            catch (Exception) { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Color.Black);
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.HighSpeed;
            lock (_lock)
            {
                if (_image != null)
                {
                    Rectangle destination = Fit(_image.Size, ClientSize);
                    g.DrawImage(_image, destination);
                }
                else if (!string.IsNullOrEmpty(_message))
                {
                    Color color = Color.FromArgb(150, 160, 172);
                    TextRenderer.DrawText(g, _message, Font, ClientRectangle, color,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                            | TextFormatFlags.WordBreak);
                }
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || FocusClicked == null) return;
            Rectangle destination;
            lock (_lock)
            {
                if (_image == null) return;
                destination = Fit(_image.Size, ClientSize);
            }
            if (!destination.Contains(e.Location)) return;
            double u = (e.X - destination.Left) / (double)destination.Width;
            double v = (e.Y - destination.Top) / (double)destination.Height;
            if (u < 0) u = 0;
            if (u > 1) u = 1;
            if (v < 0) v = 0;
            if (v > 1) v = 1;
            FocusClicked(this, new FocusEventArgs(u, v));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                lock (_lock)
                {
                    if (_image != null)
                    {
                        _image.Dispose();
                        _image = null;
                    }
                }
            }
            base.Dispose(disposing);
        }

        public static Rectangle Fit(Size image, Size box)
        {
            if (image.Width <= 0 || image.Height <= 0 || box.Width <= 0 || box.Height <= 0)
            {
                return Rectangle.Empty;
            }
            double scale = Math.Min((double)box.Width / image.Width, (double)box.Height / image.Height);
            int width = Math.Max(1, (int)Math.Round(image.Width * scale));
            int height = Math.Max(1, (int)Math.Round(image.Height * scale));
            return new Rectangle((box.Width - width) / 2, (box.Height - height) / 2, width, height);
        }
    }
}
