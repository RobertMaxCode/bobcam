using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace CamLink
{
    static class Json
    {
        static readonly JavaScriptSerializer Serializer = new JavaScriptSerializer();

        public static Dictionary<string, object> Parse(string text)
        {
            object value = Serializer.DeserializeObject(text);
            return value as Dictionary<string, object>;
        }

        public static double Num(Dictionary<string, object> d, string key, double fallback)
        {
            object value;
            if (d != null && d.TryGetValue(key, out value) && value != null)
            {
                try { return Convert.ToDouble(value, CultureInfo.InvariantCulture); }
                catch (Exception) { }
            }
            return fallback;
        }

        public static bool Bool(Dictionary<string, object> d, string key, bool fallback)
        {
            object value;
            if (d != null && d.TryGetValue(key, out value) && value != null)
            {
                try { return Convert.ToBoolean(value); }
                catch (Exception) { }
            }
            return fallback;
        }

        public static string Str(Dictionary<string, object> d, string key, string fallback)
        {
            object value;
            if (d != null && d.TryGetValue(key, out value) && value != null)
            {
                return Convert.ToString(value, CultureInfo.InvariantCulture);
            }
            return fallback;
        }

        public static List<string> Arr(Dictionary<string, object> d, string key)
        {
            List<string> list = new List<string>();
            object value;
            object[] items = null;
            if (d != null && d.TryGetValue(key, out value)) items = value as object[];
            if (items != null)
            {
                foreach (object item in items)
                {
                    if (item != null) list.Add(Convert.ToString(item, CultureInfo.InvariantCulture));
                }
            }
            return list;
        }

        public static List<object> Items(Dictionary<string, object> d, string key)
        {
            List<object> list = new List<object>();
            object value;
            object[] items = null;
            if (d != null && d.TryGetValue(key, out value)) items = value as object[];
            if (items != null)
            {
                foreach (object item in items)
                {
                    if (item != null) list.Add(item);
                }
            }
            return list;
        }

        public static string F(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }

    static class Net
    {
        public const int Port = 4799;

        public static bool Probe(string host, int timeoutMs)
        {
            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(
                        "http://" + host + ":" + Port + "/ping");
                request.Timeout = timeoutMs;
                request.ReadWriteTimeout = timeoutMs;
                request.Proxy = null;
                request.KeepAlive = false;
                request.AllowAutoRedirect = false;
                using (WebResponse response = request.GetResponse())
                using (StreamReader reader = new StreamReader(response.GetResponseStream()))
                {
                    char[] buffer = new char[512];
                    int read = reader.Read(buffer, 0, buffer.Length);
                    string body = new string(buffer, 0, read);
                    return body.IndexOf("bobcam", StringComparison.OrdinalIgnoreCase) >= 0
                            || body.IndexOf("CamLink", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static List<string> Candidates()
        {
            List<string> usb = new List<string>();
            List<string> others = new List<string>();
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    string description = (ni.Description + " " + ni.Name).ToLowerInvariant();
                    bool isUsb = description.Contains("rndis") || description.Contains("usb")
                            || description.Contains("tether") || description.Contains("ncm")
                            || description.Contains("android") || description.Contains("samsung");
                    foreach (GatewayIPAddressInformation gateway in ni.GetIPProperties().GatewayAddresses)
                    {
                        IPAddress address = gateway.Address;
                        if (address == null || address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string text = address.ToString();
                        if (text == "0.0.0.0") continue;
                        if (isUsb)
                        {
                            if (!usb.Contains(text)) usb.Add(text);
                        }
                        else if (!others.Contains(text))
                        {
                            others.Add(text);
                        }
                    }
                }
            }
            catch (Exception) { }

            foreach (string common in new string[] { "192.168.42.129", "192.168.42.1" })
            {
                if (!usb.Contains(common) && !others.Contains(common)) others.Add(common);
            }

            List<string> result = new List<string>();
            result.AddRange(usb);
            foreach (string host in others)
            {
                if (!result.Contains(host)) result.Add(host);
            }
            return result;
        }

        public static string NormalizeHost(string text)
        {
            if (text == null) return "";
            string host = text.Trim();
            if (host.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) host = host.Substring(7);
            if (host.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) host = host.Substring(8);
            int slash = host.IndexOf('/');
            if (slash > 0) host = host.Substring(0, slash);
            int colon = host.IndexOf(':');
            if (colon > 0) host = host.Substring(0, colon);
            return host.Trim();
        }
    }

    class CamClient : IDisposable
    {
        readonly HttpClient _http;
        readonly string _host;

        /** Cabecera Basic ya montada, o null si el servidor no usa clave. */
        public string Authorization { get; private set; }

        public CamClient(string host, string token)
        {
            _host = host;
            HttpClientHandler handler = new HttpClientHandler();
            handler.AllowAutoRedirect = false;
            handler.UseProxy = false;
            _http = new HttpClient(handler);
            _http.Timeout = TimeSpan.FromSeconds(20);
            _http.MaxResponseContentBufferSize = 2 * 1024 * 1024;
            if (!string.IsNullOrEmpty(token))
            {
                Authorization = "Basic " + Convert.ToBase64String(
                        Encoding.UTF8.GetBytes("bobcam:" + token));
                _http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", Authorization);
            }
        }

        public string Host { get { return _host; } }

        public string Url(string path)
        {
            return "http://" + _host + ":" + Net.Port + path;
        }

        public Dictionary<string, object> Caps()
        {
            string text = Get("/caps");
            Dictionary<string, object> caps = Json.Parse(text);
            if (caps == null) throw new InvalidDataException("Respuesta de capacidades no válida");
            return caps;
        }

        public Dictionary<string, object> Control(string query)
        {
            string text = Get("/control?" + query);
            Dictionary<string, object> caps = Json.Parse(text);
            if (caps == null) throw new InvalidDataException("Respuesta de control no válida");
            return caps;
        }

        string Get(string path)
        {
            using (HttpResponseMessage response = _http.GetAsync(Url(path)).Result)
            {
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    throw new InvalidDataException("Clave incorrecta o ausente");
                }
                response.EnsureSuccessStatusCode();
                return response.Content.ReadAsStringAsync().Result;
            }
        }

        public void Dispose()
        {
            _http.Dispose();
        }
    }

    /** Ajustes locales del PC. La clave es un token de LAN, no una contraseña de cuenta. */
    static class Prefs
    {
        const string KeyPath = @"Software\bobcam";

        public static string Get(string name)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(KeyPath))
                {
                    return key == null ? "" : (key.GetValue(name) as string) ?? "";
                }
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static void Set(string name, string value)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(KeyPath))
                {
                    key.SetValue(name, value ?? "");
                }
            }
            catch (Exception) { }
        }
    }

    /** Parser incremental del multipart/x-mixed-replace que sirve la app del móvil. */
    class MjpegReader
    {
        readonly Stream _stream;
        byte[] _buffer = new byte[64 * 1024];
        int _length;

        public MjpegReader(Stream stream)
        {
            _stream = stream;
        }

        public byte[] ReadFrame()
        {
            while (true)
            {
                int headerEnd = FindHeaderEnd();
                if (headerEnd >= 0)
                {
                    string headers = Encoding.ASCII.GetString(_buffer, 0, headerEnd);
                    int contentLength = ParseContentLength(headers);
                    if (contentLength <= 0) throw new IOException("MJPEG sin Content-Length");
                    if (contentLength > 32 * 1024 * 1024) throw new IOException("Frame MJPEG demasiado grande");
                    int frameStart = headerEnd + 4;
                    while (_length < frameStart + contentLength)
                    {
                        if (!Fill()) return null;
                    }
                    byte[] frame = new byte[contentLength];
                    Buffer.BlockCopy(_buffer, frameStart, frame, 0, contentLength);
                    int consumed = frameStart + contentLength;
                    Buffer.BlockCopy(_buffer, consumed, _buffer, 0, _length - consumed);
                    _length -= consumed;
                    return frame;
                }
                if (!Fill()) return null;
            }
        }

        bool Fill()
        {
            if (_length == _buffer.Length)
            {
                if (_buffer.Length >= 1024 * 1024) throw new IOException("Cabecera MJPEG demasiado grande");
                Array.Resize(ref _buffer, _buffer.Length * 2);
            }
            int read = _stream.Read(_buffer, _length, _buffer.Length - _length);
            if (read <= 0) return false;
            _length += read;
            return true;
        }

        int FindHeaderEnd()
        {
            for (int i = 0; i + 3 < _length; i++)
            {
                if (_buffer[i] == '\r' && _buffer[i + 1] == '\n'
                        && _buffer[i + 2] == '\r' && _buffer[i + 3] == '\n')
                {
                    return i;
                }
            }
            return -1;
        }

        static int ParseContentLength(string headers)
        {
            string[] lines = headers.Split(new string[] { "\r\n" }, StringSplitOptions.None);
            foreach (string line in lines)
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                {
                    string value = line.Substring(15).Trim();
                    int length;
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out length))
                    {
                        return length;
                    }
                }
            }
            return -1;
        }
    }
}
