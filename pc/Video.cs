using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Threading;

namespace CamLink
{
    static class ImgUtil
    {
        public static Bitmap Decode(byte[] jpeg)
        {
            using (MemoryStream stream = new MemoryStream(jpeg))
            using (Image image = Image.FromStream(stream))
            {
                return new Bitmap(image);
            }
        }

        public static void Orient(Bitmap bitmap, int rotation, bool mirror)
        {
            switch (rotation)
            {
                case 90: bitmap.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
                case 180: bitmap.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
                case 270: bitmap.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
            }
            if (mirror) bitmap.RotateFlip(RotateFlipType.RotateNoneFlipX);
        }

        public static ImageCodecInfo JpegEncoder()
        {
            foreach (ImageCodecInfo codec in ImageCodecInfo.GetImageEncoders())
            {
                if (codec.FormatID == ImageFormat.Jpeg.Guid) return codec;
            }
            return null;
        }

        public static void SaveJpeg(Image image, Stream output, long quality)
        {
            ImageCodecInfo codec = JpegEncoder();
            using (EncoderParameters parameters = new EncoderParameters(1))
            {
                parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                image.Save(output, codec, parameters);
            }
        }
    }

    /** AVI clásico con chunks MJPG. Límite de 2 GB del formato; se para solo al acercarse. */
    class AviWriter
    {
        const long MaxSize = 0x7F000000L;

        readonly FileStream _file;
        readonly BinaryWriter _writer;
        readonly int _width;
        readonly int _height;
        readonly int _fps;
        readonly List<uint> _offsets = new List<uint>();
        readonly List<uint> _sizes = new List<uint>();
        long _riffPosition;
        long _moviSizePosition;
        long _moviBasePosition;
        long _framesPosition;
        long _lengthPosition;

        public bool Full { get; private set; }
        public int Width { get { return _width; } }
        public int Height { get { return _height; } }

        public AviWriter(string path, int width, int height, int fps)
        {
            _width = width;
            _height = height;
            _fps = fps < 1 ? 30 : fps;
            _file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, 1 << 16);
            _writer = new BinaryWriter(_file);
            WriteHeader();
        }

        void FourCC(string value)
        {
            _writer.Write(Encoding.ASCII.GetBytes(value));
        }

        void Patch(long position, uint value)
        {
            long current = _file.Position;
            _file.Position = position;
            _writer.Write(value);
            _file.Position = current;
        }

        void PatchSize(long sizePosition)
        {
            long end = _file.Position;
            Patch(sizePosition, (uint)(end - (sizePosition + 4)));
        }

        void WriteHeader()
        {
            FourCC("RIFF");
            _riffPosition = _file.Position;
            _writer.Write(0u);
            FourCC("AVI ");

            FourCC("LIST");
            long hdrlPosition = _file.Position;
            _writer.Write(0u);
            FourCC("hdrl");

            FourCC("avih");
            _writer.Write(56u);
            _writer.Write((uint)Math.Max(1, 1000000 / _fps));
            _writer.Write(0u);
            _writer.Write(0u);
            _writer.Write(0x10u);
            _framesPosition = _file.Position;
            _writer.Write(0u);
            _writer.Write(0u);
            _writer.Write(1u);
            _writer.Write(0u);
            _writer.Write((uint)_width);
            _writer.Write((uint)_height);
            for (int i = 0; i < 4; i++) _writer.Write(0u);

            FourCC("LIST");
            long strlPosition = _file.Position;
            _writer.Write(0u);
            FourCC("strl");

            FourCC("strh");
            _writer.Write(56u);
            FourCC("vids");
            FourCC("MJPG");
            _writer.Write(0u);
            _writer.Write((ushort)0);
            _writer.Write((ushort)0);
            _writer.Write(0u);
            _writer.Write(1u);
            _writer.Write((uint)_fps);
            _writer.Write(0u);
            _lengthPosition = _file.Position;
            _writer.Write(0u);
            _writer.Write(0u);
            _writer.Write(0xFFFFFFFFu);
            _writer.Write(0u);
            _writer.Write((short)0);
            _writer.Write((short)0);
            _writer.Write((short)_width);
            _writer.Write((short)_height);

            FourCC("strf");
            _writer.Write(40u);
            _writer.Write(40u);
            _writer.Write(_width);
            _writer.Write(_height);
            _writer.Write((ushort)1);
            _writer.Write((ushort)24);
            FourCC("MJPG");
            _writer.Write((uint)(_width * _height * 3));
            _writer.Write(0);
            _writer.Write(0);
            _writer.Write(0u);
            _writer.Write(0u);

            PatchSize(strlPosition);
            PatchSize(hdrlPosition);

            FourCC("LIST");
            _moviSizePosition = _file.Position;
            _writer.Write(0u);
            _moviBasePosition = _file.Position;
            FourCC("movi");
        }

        public void WriteFrame(byte[] jpeg)
        {
            if (Full || jpeg == null) return;
            if (_file.Position + jpeg.Length + 64 > MaxSize)
            {
                Full = true;
                return;
            }
            long start = _file.Position;
            FourCC("00dc");
            _writer.Write((uint)jpeg.Length);
            _writer.Write(jpeg);
            if ((jpeg.Length & 1) != 0) _writer.Write((byte)0);
            _offsets.Add((uint)(start - _moviBasePosition));
            _sizes.Add((uint)jpeg.Length);
        }

        public void Close()
        {
            long moviEnd = _file.Position;
            Patch(_moviSizePosition, (uint)(moviEnd - (_moviSizePosition + 4)));

            FourCC("idx1");
            _writer.Write((uint)(_offsets.Count * 16));
            for (int i = 0; i < _offsets.Count; i++)
            {
                FourCC("00dc");
                _writer.Write(0x10u);
                _writer.Write(_offsets[i]);
                _writer.Write(_sizes[i]);
            }

            long end = _file.Position;
            Patch(_riffPosition, (uint)(end - 8));
            Patch(_framesPosition, (uint)_offsets.Count);
            Patch(_lengthPosition, (uint)_offsets.Count);

            _writer.Flush();
            _file.Flush();
            _file.Close();
        }
    }

    /** Codifica en segundo plano los JPEG recibidos a un AVI ya orientado. */
    class Recorder
    {
        readonly BlockingCollection<byte[]> _queue = new BlockingCollection<byte[]>(240);
        readonly Thread _thread;
        readonly int _rotation;
        readonly bool _mirror;
        readonly string _path;
        AviWriter _writer;

        public volatile string Error;

        public string Path { get { return _path; } }

        public Recorder(string path, int rotation, bool mirror)
        {
            _path = path;
            _rotation = rotation;
            _mirror = mirror;
            _thread = new Thread(Run);
            _thread.IsBackground = true;
            _thread.Start();
        }

        public void Add(byte[] jpeg)
        {
            if (jpeg == null) return;
            try { _queue.TryAdd(jpeg); }
            catch (Exception) { }
        }

        public void Stop()
        {
            try { _queue.CompleteAdding(); }
            catch (Exception) { }
            _thread.Join(10000);
        }

        void Run()
        {
            try
            {
                foreach (byte[] jpeg in _queue.GetConsumingEnumerable())
                {
                    Bitmap bitmap = null;
                    try
                    {
                        bitmap = ImgUtil.Decode(jpeg);
                        ImgUtil.Orient(bitmap, _rotation, _mirror);
                        if (_writer == null) _writer = new AviWriter(_path, bitmap.Width, bitmap.Height, 30);
                        if (bitmap.Width != _writer.Width || bitmap.Height != _writer.Height) continue;
                        if (_writer.Full) continue;
                        using (MemoryStream frame = new MemoryStream())
                        {
                            ImgUtil.SaveJpeg(bitmap, frame, 88);
                            _writer.WriteFrame(frame.ToArray());
                        }
                    }
                    catch (Exception ex)
                    {
                        Error = ex.Message;
                    }
                    finally
                    {
                        if (bitmap != null) bitmap.Dispose();
                    }
                }
            }
            finally
            {
                if (_writer != null)
                {
                    try { _writer.Close(); }
                    catch (Exception ex) { Error = ex.Message; }
                }
            }
        }
    }
}
