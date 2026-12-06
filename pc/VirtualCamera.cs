using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace CamLink
{
    /**
     * Cámara virtual de Windows. Reutiliza el filtro DirectShow "DroidCam Source 2"
     * ya instalado (firmado) y le inyecta frames por su mapa de memoria compartido.
     * Lo registramos como una instancia propia llamada "bobcam" en HKCU: no hace
     * falta administrador. El filtro solo admite 640x480 a 30 fps.
     */
    class VirtualCamera : IDisposable
    {
        public const int Width = 640;
        public const int Height = 480;
        const int FrameBytes = Width * Height * 3;
        const int MapSize = 0x5eec00; // 1920*1080*3, tamaño que reserva el filtro
        const string FilterClsid = "{9E2FBAC0-C951-4AA8-BFA9-4B196644964C}";
        const string CategoryClsid = "{860BB310-5D01-11D0-BD3B-00A0C911CE86}";
        const string InstanceClsid = "{B0BCA000-0001-4B0B-9000-B0BCA0000001}";
        const string MappingName = "DroidCam_vcd_mmap";
        const string EventWrite = @"Global\DroidCam_vcd_write";
        const string EventSrc2 = @"Global\DroidCam_vcd_src2";

        readonly object _frameLock = new object();
        readonly byte[] _frame = new byte[FrameBytes];
        readonly Bitmap _scaled;
        readonly Graphics _graphics;
        Thread _thread;
        volatile bool _running;
        volatile bool _available;
        volatile string _status = "";

        public bool Available { get { return _available; } }
        public bool Running { get { return _running; } }
        public string Status { get { return _status; } }

        public VirtualCamera()
        {
            _scaled = new Bitmap(Width, Height, PixelFormat.Format24bppRgb);
            _graphics = Graphics.FromImage(_scaled);
            _graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
            _graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            _graphics.SmoothingMode = SmoothingMode.AntiAlias;

            _available = DetectFilter();
            if (_available)
            {
                try
                {
                    RegisterDevice();
                    _status = "bobcam · 640×480 · 30 fps";
                }
                catch (Exception ex)
                {
                    _available = false;
                    _status = "No se pudo registrar la cámara virtual: " + ex.Message;
                }
            }
            if (!_available)
            {
                if (string.IsNullOrEmpty(_status))
                {
                    _status = "No disponible: falta el filtro virtual de DroidCam.";
                }
                return;
            }

            DrawPlaceholder("Conecta el móvil y pulsa Conectar");
            _running = true;
            _thread = new Thread(FeedLoop);
            _thread.IsBackground = true;
            _thread.Start();
        }

        static bool DetectFilter()
        {
            try
            {
                using (RegistryKey key = Registry.ClassesRoot.OpenSubKey(
                        @"CLSID\" + FilterClsid + @"\InprocServer32"))
                {
                    if (key == null) return false;
                    string path = key.GetValue(null) as string;
                    if (string.IsNullOrEmpty(path)) return false;
                    return File.Exists(path.Trim('"'));
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        static void RegisterDevice()
        {
            byte[] filterData = new byte[] { 2, 0, 0, 0, 0, 0, 0, 0 };
            try
            {
                using (RegistryKey source = Registry.ClassesRoot.OpenSubKey(
                        @"CLSID\" + CategoryClsid + @"\Instance\" + FilterClsid))
                {
                    if (source != null)
                    {
                        byte[] data = source.GetValue("FilterData") as byte[];
                        if (data != null && data.Length > 0) filterData = data;
                    }
                }
            }
            catch (Exception) { }

            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(
                    @"Software\Classes\CLSID\" + CategoryClsid + @"\Instance\" + InstanceClsid))
            {
                key.SetValue("FriendlyName", "bobcam", RegistryValueKind.String);
                key.SetValue("CLSID", FilterClsid, RegistryValueKind.String);
                key.SetValue("DevicePath", "bobcam:2", RegistryValueKind.String);
                key.SetValue("FilterData", filterData, RegistryValueKind.Binary);
            }
        }

        public void Feed(Bitmap source)
        {
            if (!_available || !_running || source == null) return;
            lock (_frameLock)
            {
                _graphics.ResetTransform();
                _graphics.Clear(Color.Black);
                Rectangle destination = VideoPanel.Fit(source.Size, new Size(Width, Height));
                _graphics.DrawImage(source, destination);
                CopyScaledToFrame();
            }
        }

        public void ShowPlaceholder(string subtitle)
        {
            if (!_available) return;
            DrawPlaceholder(subtitle);
        }

        void DrawPlaceholder(string subtitle)
        {
            lock (_frameLock)
            {
                _graphics.ResetTransform();
                _graphics.Clear(Color.FromArgb(11, 15, 20));
                using (Font titleFont = new Font("Segoe UI", 64f, FontStyle.Bold))
                using (Font subtitleFont = new Font("Segoe UI", 20f, FontStyle.Regular))
                using (SolidBrush accent = new SolidBrush(Color.FromArgb(0, 209, 178)))
                using (SolidBrush text = new SolidBrush(Color.FromArgb(220, 230, 240)))
                using (StringFormat centered = new StringFormat())
                {
                    centered.Alignment = StringAlignment.Center;
                    centered.LineAlignment = StringAlignment.Center;
                    _graphics.DrawString("bobcam", titleFont, accent,
                            new RectangleF(0, 95, Width, 110), centered);
                    _graphics.DrawString(subtitle, subtitleFont, text,
                            new RectangleF(30, 230, Width - 60, 120), centered);
                }
                CopyScaledToFrame();
            }
        }

        void CopyScaledToFrame()
        {
            BitmapData data = _scaled.LockBits(new Rectangle(0, 0, Width, Height),
                    ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                int rowBytes = Width * 3;
                for (int y = 0; y < Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride),
                            _frame, (Height - 1 - y) * rowBytes, rowBytes);
                }
            }
            finally
            {
                _scaled.UnlockBits(data);
            }
        }

        void FeedLoop()
        {
            try
            {
                using (MemoryMappedFile mapping = MemoryMappedFile.CreateOrOpen(
                        MappingName, MapSize, MemoryMappedFileAccess.ReadWrite))
                using (MemoryMappedViewAccessor view = mapping.CreateViewAccessor(
                        0, FrameBytes, MemoryMappedFileAccess.ReadWrite))
                using (EventWaitHandle write = new EventWaitHandle(false,
                        EventResetMode.ManualReset, EventWrite))
                using (EventWaitHandle src2 = new EventWaitHandle(false,
                        EventResetMode.ManualReset, EventSrc2))
                {
                    while (_running)
                    {
                        if (!src2.WaitOne(250)) continue;
                        lock (_frameLock)
                        {
                            view.WriteArray(0, _frame, 0, FrameBytes);
                        }
                        src2.Reset();
                        write.Set();
                    }
                }
            }
            catch (Exception ex)
            {
                _status = "Error de cámara virtual: " + ex.Message;
            }
        }

        public void Dispose()
        {
            if (_running)
            {
                DrawPlaceholder("bobcam cerrado");
            }
            _running = false;
            if (_thread != null)
            {
                try { _thread.Join(600); } catch (Exception) { }
            }
            _graphics.Dispose();
            _scaled.Dispose();
        }
    }
}
