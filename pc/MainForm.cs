using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace CamLink
{
    class NamedItem
    {
        public readonly string Name;
        public readonly string Label;

        public NamedItem(string name, string label)
        {
            Name = name;
            Label = label;
        }

        public override string ToString()
        {
            return Label;
        }
    }

    class MainForm : Form
    {
        const int ControlWidth = 252;

        readonly string _initialHost;
        readonly string _initialToken;
        readonly System.Windows.Forms.Timer _applyTimer = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer _capsTimer = new System.Windows.Forms.Timer();
        readonly Stopwatch _fpsWatch = Stopwatch.StartNew();
        readonly object _sendGate = new object();
        readonly AutoResetEvent _sendEvent = new AutoResetEvent(false);
        volatile bool _capsFetching;

        volatile bool _connected;
        volatile bool _closing;
        volatile bool _senderRun = true;
        volatile int _generation;
        volatile int _rotation;
        volatile bool _mirror;
        volatile HttpResponseMessage _streamResponse;

        bool _suppress;
        bool _connecting;
        bool _recording;
        bool _fullscreen;
        bool _rotationUserSet;
        bool _torchAvailable;
        string _fpsNote = "";
        FormWindowState _previousState;
        FormBorderStyle _previousBorder;

        CamClient _client;
        Dictionary<string, object> _caps;
        Recorder _recorder;
        VirtualCamera _virtualCamera;
        Thread _streamThread;
        Thread _sendThread;
        string _pendingQuery;
        bool _pendingRefresh;
        int _pendingGeneration;
        string _lastFolder;

        int _sensorOrientation = 90;
        double _maxZoom = 1;
        double _focusMax;
        double _evStep = 1;
        double _evMin;
        double _evMax;
        double _isoMin = 100;
        double _isoMax = 3200;
        double _shutterMinUs = 30;
        double _shutterMaxUs = 500000;

        int _framesThisSecond;
        long _bytesThisSecond;

        ToolStrip _toolbar;
        ToolStripButton _btnConnect;
        ToolStripTextBox _txtHost;
        ToolStripTextBox _txtToken;
        ToolStripButton _btnShot;
        ToolStripButton _btnRec;
        ToolStripButton _btnFolder;
        ToolStripButton _btnFull;
        ToolStripLabel _lblConn;
        StatusStrip _status;
        ToolStripStatusLabel _statusLabel;
        ToolStripStatusLabel _statsStatus;
        readonly ToolTip _tips = new ToolTip();
        VideoPanel _video;
        FlowLayoutPanel _side;
        ComboBox _cmbCamera;
        ComboBox _cmbSize;
        ComboBox _cmbFps;
        Label _lblFpsNote;
        CheckBox _chkSave;
        ComboBox _cmbKbps;
        ComboBox _cmbRotation;
        ComboBox _cmbFocus;
        ComboBox _cmbExposure;
        ComboBox _cmbWb;
        CheckBox _chkMirror;
        CheckBox _chkTorch;
        TrackBar _trkQuality;
        TrackBar _trkZoom;
        TrackBar _trkFocus;
        TrackBar _trkEv;
        TrackBar _trkIso;
        TrackBar _trkShutter;
        Label _lblQuality;
        Label _lblZoom;
        Label _lblFocusDist;
        Label _lblEv;
        Label _lblIso;
        Label _lblShutter;
        Label _lblStats;

        public MainForm(string initialHost, string initialToken)
        {
            _initialHost = initialHost;
            _initialToken = initialToken;
            Text = "bobcam · Cámara del móvil por USB o WiFi";
            Width = 1200;
            Height = 800;
            MinimumSize = new Size(920, 620);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Font;
            Font = new Font("Segoe UI", 9.75f);
            KeyPreview = true;

            BuildUi();

            _applyTimer.Interval = 130;
            _applyTimer.Tick += OnApplyTick;

            _capsTimer.Interval = 2000;
            _capsTimer.Tick += OnCapsTick;
            _capsTimer.Start();

            KeyDown += OnKeyDown;
            FormClosing += OnFormClosing;

            _sendThread = new Thread(SenderLoop);
            _sendThread.IsBackground = true;
            _sendThread.Start();
        }

        // ------------------------------------------------------------------ UI

        void BuildUi()
        {
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 3;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            _toolbar = BuildToolbar();
            _toolbar.Dock = DockStyle.Fill;
            root.Controls.Add(_toolbar, 0, 0);

            TableLayoutPanel body = new TableLayoutPanel();
            body.Dock = DockStyle.Fill;
            body.ColumnCount = 2;
            body.RowCount = 1;
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.Controls.Add(body, 0, 1);

            _video = new VideoPanel();
            _video.Dock = DockStyle.Fill;
            _video.Margin = new Padding(0);
            _video.SetMessage("Sin conexión\n\n"
                    + "Copia la clave que muestra la app bobcam.\n"
                    + "Por cable: conecta el móvil y activa «Anclaje a red USB».\n"
                    + "Por WiFi: escribe arriba la IP que muestra la app.\n"
                    + "Pulsa Conectar.");
            _video.FocusClicked += OnVideoFocus;
            _video.DoubleClick += delegate { ToggleFullscreen(); };
            body.Controls.Add(_video, 0, 0);

            _side = new FlowLayoutPanel();
            _side.Dock = DockStyle.Fill;
            _side.FlowDirection = FlowDirection.TopDown;
            _side.WrapContents = false;
            _side.AutoScroll = true;
            _side.Padding = new Padding(14, 8, 14, 12);
            _side.BackColor = Color.FromArgb(246, 247, 249);
            BuildSidePanel();
            body.Controls.Add(_side, 1, 0);

            _status = new StatusStrip();
            _status.SizingGrip = false;
            _statusLabel = new ToolStripStatusLabel("");
            _statusLabel.Spring = true;
            _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            _statsStatus = new ToolStripStatusLabel("");
            _statsStatus.Alignment = ToolStripItemAlignment.Right;
            _status.Items.Add(_statusLabel);
            _status.Items.Add(_statsStatus);
            _status.Dock = DockStyle.Fill;
            root.Controls.Add(_status, 0, 2);

            UpdateUiEnabled();

            _virtualCamera = new VirtualCamera();
        }

        ToolStrip BuildToolbar()
        {
            ToolStrip toolbar = new ToolStrip();
            toolbar.GripStyle = ToolStripGripStyle.Hidden;
            toolbar.CanOverflow = false;
            toolbar.Padding = new Padding(8, 3, 8, 3);
            toolbar.BackColor = Color.FromArgb(246, 247, 249);

            _btnConnect = ToolButton("Conectar");
            _btnConnect.Click += delegate { ConnectFromUi(); };

            _txtHost = new ToolStripTextBox();
            _txtHost.Width = 130;
            _txtHost.ToolTipText = "IP del móvil por WiFi (vacío = buscar por USB)";
            _txtHost.Text = _initialHost ?? Prefs.Get("Host");
            _txtHost.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    ConnectFromUi();
                    e.SuppressKeyPress = true;
                }
            };

            _txtToken = new ToolStripTextBox();
            _txtToken.Width = 110;
            _txtToken.ToolTipText = "Clave que muestra la app bobcam (se recuerda en este PC)";
            _txtToken.TextBox.PasswordChar = '●';
            _txtToken.Text = _initialToken ?? Prefs.Get("Token");
            _txtToken.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    ConnectFromUi();
                    e.SuppressKeyPress = true;
                }
            };

            _btnShot = ToolButton("Foto");
            _btnShot.Click += delegate { Snapshot(); };

            _btnRec = ToolButton("Grabar");
            _btnRec.Click += delegate { ToggleRecording(); };

            _btnFolder = ToolButton("Carpeta");
            _btnFolder.Click += delegate { OpenFolder(); };

            _btnFull = ToolButton("Pantalla completa");
            _btnFull.Click += delegate { ToggleFullscreen(); };

            _lblConn = new ToolStripLabel("Sin conexión");
            _lblConn.ForeColor = Color.DimGray;
            _lblConn.Margin = new Padding(18, 0, 0, 0);

            toolbar.Items.AddRange(new ToolStripItem[] {
                _btnConnect, _txtHost, new ToolStripLabel("Clave"), _txtToken, new ToolStripSeparator(),
                _btnShot, _btnRec, _btnFolder, new ToolStripSeparator(),
                _btnFull, new ToolStripSeparator(), _lblConn
            });
            return toolbar;
        }

        static ToolStripButton ToolButton(string text)
        {
            ToolStripButton button = new ToolStripButton(text);
            button.DisplayStyle = ToolStripItemDisplayStyle.Text;
            button.AutoToolTip = false;
            return button;
        }

        void BuildSidePanel()
        {
            _side.Controls.Add(SectionLabel("CÁMARA"));
            _cmbCamera = Combo();
            _cmbCamera.DropDownWidth = 380;
            _cmbCamera.SelectedIndexChanged += OnCameraChanged;
            AddSide(_cmbCamera);

            _side.Controls.Add(Caption("Resolución"));
            _cmbSize = Combo();
            _cmbSize.SelectedIndexChanged += OnSizeChanged;
            AddSide(_cmbSize);

            _side.Controls.Add(Caption("FPS"));
            _cmbFps = Combo();
            _cmbFps.SelectedIndexChanged += OnFpsChanged;
            AddSide(_cmbFps);

            _lblFpsNote = new Label();
            _lblFpsNote.AutoSize = true;
            _lblFpsNote.MaximumSize = new Size(ControlWidth, 0);
            _lblFpsNote.Margin = new Padding(0, 2, 0, 4);
            _lblFpsNote.ForeColor = Color.Firebrick;
            _lblFpsNote.Visible = false;
            _side.Controls.Add(_lblFpsNote);

            _side.Controls.Add(SectionLabel("DATOS E IMAGEN"));
            _chkSave = Check("Ahorro de datos");
            _chkSave.Checked = true;
            _chkSave.CheckedChanged += OnSaveChanged;
            AddSide(_chkSave);

            _side.Controls.Add(Caption("Límite de datos"));
            _cmbKbps = Combo();
            _cmbKbps.Items.Add(new NamedItem("4000", "4 Mbps"));
            _cmbKbps.Items.Add(new NamedItem("6000", "6 Mbps"));
            _cmbKbps.Items.Add(new NamedItem("8000", "8 Mbps"));
            _cmbKbps.Items.Add(new NamedItem("12000", "12 Mbps"));
            _cmbKbps.SelectedIndex = 2;
            _cmbKbps.SelectedIndexChanged += OnKbpsChanged;
            AddSide(_cmbKbps);

            _lblQuality = Caption("Calidad JPEG: 65");
            _side.Controls.Add(_lblQuality);
            _trkQuality = Slider(20, 95, 65);
            _trkQuality.ValueChanged += delegate
            {
                UpdateLabels();
                ScheduleApply();
            };
            AddSide(_trkQuality);

            _chkTorch = Check("Linterna");
            _chkTorch.CheckedChanged += delegate { ScheduleApply(); };
            AddSide(_chkTorch);

            _chkMirror = Check("Espejo horizontal");
            _chkMirror.CheckedChanged += OnMirrorChanged;
            AddSide(_chkMirror);

            _side.Controls.Add(Caption("Rotación"));
            _cmbRotation = Combo();
            _cmbRotation.Items.Add("0°");
            _cmbRotation.Items.Add("90°");
            _cmbRotation.Items.Add("180°");
            _cmbRotation.Items.Add("270°");
            _cmbRotation.SelectedIndex = 1;
            _cmbRotation.SelectedIndexChanged += OnRotationChanged;
            AddSide(_cmbRotation);

            _lblZoom = Caption("Zoom: 1.0×");
            _side.Controls.Add(_lblZoom);
            _trkZoom = Slider(0, 1000, 0);
            _trkZoom.ValueChanged += delegate
            {
                UpdateLabels();
                ScheduleApply();
            };
            AddSide(_trkZoom);

            _side.Controls.Add(SectionLabel("ENFOQUE Y EXPOSICIÓN"));
            _side.Controls.Add(Caption("Enfoque"));
            _cmbFocus = Combo();
            _cmbFocus.Items.Add("Automático");
            _cmbFocus.Items.Add("Manual");
            _cmbFocus.SelectedIndex = 0;
            _cmbFocus.SelectedIndexChanged += OnFocusModeChanged;
            AddSide(_cmbFocus);

            _lblFocusDist = Caption("Distancia: ∞");
            _side.Controls.Add(_lblFocusDist);
            _trkFocus = Slider(0, 1000, 0);
            _trkFocus.ValueChanged += delegate
            {
                UpdateLabels();
                ScheduleApply();
            };
            AddSide(_trkFocus);

            _side.Controls.Add(Caption("Exposición"));
            _cmbExposure = Combo();
            _cmbExposure.Items.Add("Automática");
            _cmbExposure.Items.Add("Manual");
            _cmbExposure.SelectedIndex = 0;
            _cmbExposure.SelectedIndexChanged += OnExposureModeChanged;
            AddSide(_cmbExposure);

            _lblEv = Caption("Compensación: 0.0 EV");
            _side.Controls.Add(_lblEv);
            _trkEv = Slider(-20, 20, 0);
            _trkEv.ValueChanged += delegate
            {
                UpdateLabels();
                ScheduleApply();
            };
            AddSide(_trkEv);

            _lblIso = Caption("ISO: 400");
            _side.Controls.Add(_lblIso);
            _trkIso = Slider(0, 1000, 0);
            _trkIso.ValueChanged += delegate
            {
                UpdateLabels();
                ScheduleApply();
            };
            AddSide(_trkIso);

            _lblShutter = Caption("Obturador: 1/30 s");
            _side.Controls.Add(_lblShutter);
            _trkShutter = Slider(0, 1000, 0);
            _trkShutter.ValueChanged += delegate
            {
                UpdateLabels();
                ScheduleApply();
            };
            AddSide(_trkShutter);

            _side.Controls.Add(Caption("Balance de blancos"));
            _cmbWb = Combo();
            _cmbWb.SelectedIndexChanged += delegate { ScheduleApply(); };
            AddSide(_cmbWb);

            _side.Controls.Add(SectionLabel("INFORMACIÓN"));
            _lblStats = new Label();
            _lblStats.AutoSize = false;
            _lblStats.Width = ControlWidth;
            _lblStats.Height = 56;
            _lblStats.Margin = new Padding(0, 4, 0, 0);
            _lblStats.ForeColor = Color.DimGray;
            _lblStats.Text = "—";
            _side.Controls.Add(_lblStats);

            Label hint = new Label();
            hint.Text = "Clic en el vídeo = enfocar ese punto.\nF11 = pantalla completa · Espacio = foto · R = grabar";
            hint.AutoSize = false;
            hint.Width = ControlWidth;
            hint.Height = 52;
            hint.Margin = new Padding(0, 8, 0, 0);
            hint.ForeColor = Color.DimGray;
            _side.Controls.Add(hint);

            _tips.AutoPopDelay = 8000;
            _tips.InitialDelay = 400;
            _tips.ReshowDelay = 200;
            _tips.SetToolTip(_cmbCamera, "Cualquier cámara física del móvil");
            _tips.SetToolTip(_cmbFps, "FPS máximo real; el S23 no expone 60 fps a apps externas");
            _tips.SetToolTip(_chkSave, "Baja la calidad automáticamente para respetar el límite");
            _tips.SetToolTip(_cmbKbps, "Límite de datos. A 720p el mínimo real puede ser mayor");
            _tips.SetToolTip(_trkQuality, "Calidad JPEG manual (desactiva Ahorro de datos)");
        }

        Label SectionLabel(string text)
        {
            Label label = new Label();
            label.Text = text;
            label.AutoSize = false;
            label.Width = ControlWidth;
            label.Height = 22;
            label.Margin = new Padding(0, 16, 0, 2);
            label.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            label.ForeColor = Color.FromArgb(0, 120, 100);
            return label;
        }

        Label Caption(string text)
        {
            Label label = new Label();
            label.Text = text;
            label.AutoSize = false;
            label.Width = ControlWidth;
            label.Height = 20;
            label.Margin = new Padding(0, 10, 0, 2);
            return label;
        }

        ComboBox Combo()
        {
            ComboBox combo = new ComboBox();
            combo.DropDownStyle = ComboBoxStyle.DropDownList;
            combo.Width = ControlWidth;
            combo.Margin = new Padding(0, 2, 0, 2);
            return combo;
        }

        TrackBar Slider(int min, int max, int value)
        {
            TrackBar slider = new TrackBar();
            slider.Minimum = min;
            slider.Maximum = max;
            slider.Value = value;
            slider.TickStyle = TickStyle.None;
            slider.AutoSize = false;
            slider.Height = 32;
            slider.Width = ControlWidth;
            slider.SmallChange = 1;
            slider.LargeChange = 10;
            slider.Margin = new Padding(0, 0, 0, 2);
            return slider;
        }

        CheckBox Check(string text)
        {
            CheckBox check = new CheckBox();
            check.Text = text;
            check.AutoSize = false;
            check.Width = ControlWidth;
            check.Height = 26;
            check.Margin = new Padding(0, 6, 0, 0);
            return check;
        }

        void AddSide(Control control)
        {
            control.Width = ControlWidth;
            _side.Controls.Add(control);
        }

        // ------------------------------------------------------------ conexión

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            string token = _txtToken.Text.Trim();
            if (!string.IsNullOrEmpty(_initialHost)) Connect(Net.NormalizeHost(_initialHost), token);
            else FindAndConnect(token);
        }

        void ConnectFromUi()
        {
            if (_connected)
            {
                Disconnect();
                return;
            }
            if (_connecting) return;
            string host = Net.NormalizeHost(_txtHost.Text);
            string token = _txtToken.Text.Trim();
            if (host.Length == 0) FindAndConnect(token);
            else Connect(host, token);
        }

        void FindAndConnect(string token)
        {
            if (_connecting) return;
            _connecting = true;
            _btnConnect.Enabled = false;
            string typed = Net.NormalizeHost(_txtHost.Text);
            _video.SetImage(null);
            _video.SetMessage("Buscando el móvil…\n\nActiva el anclaje USB o espera a que responda la IP");
            SetStatus("Buscando el móvil…");
            ThreadPool.QueueUserWorkItem(delegate
            {
                string found = null;
                try
                {
                    List<string> candidates = new List<string>();
                    if (typed.Length > 0) candidates.Add(typed);
                    foreach (string host in Net.Candidates())
                    {
                        if (!candidates.Contains(host)) candidates.Add(host);
                    }
                    foreach (string host in candidates)
                    {
                        if (_closing) return;
                        if (Net.Probe(host, 400))
                        {
                            found = host;
                            break;
                        }
                    }
                }
                catch (Exception) { }

                string result = found;
                Ui(delegate
                {
                    _connecting = false;
                    _btnConnect.Enabled = true;
                    if (result != null)
                    {
                        _txtHost.Text = result;
                        Connect(result, token);
                    }
                    else
                    {
                        SetStatus("No se encontró el móvil. Activa el anclaje USB o escribe la IP WiFi y la clave.");
                        _video.SetMessage("Sin conexión\n\n"
                                + "Cable: conecta el móvil y activa el anclaje USB.\n"
                                + "WiFi: escribe arriba la IP y la clave que muestra la app.\n"
                                + "Pulsa Conectar.");
                        UpdateUiEnabled();
                    }
                });
            });
        }

        void Connect(string host, string token)
        {
            if (_connecting || _connected || string.IsNullOrEmpty(host)) return;
            _connecting = true;
            _btnConnect.Enabled = false;
            _video.SetImage(null);
            _video.SetMessage("Conectando con " + host + "…");
            SetStatus("Conectando con " + host + "…");
            ThreadPool.QueueUserWorkItem(delegate
            {
                CamClient client = null;
                try
                {
                    client = new CamClient(host, token);
                    Dictionary<string, object> caps = client.Caps();
                    CamClient ready = client;
                    Ui(delegate
                    {
                        if (_closing)
                        {
                            ready.Dispose();
                            return;
                        }
                        Prefs.Set("Host", host);
                        Prefs.Set("Token", token);
                        OnConnected(ready, host, caps);
                    });
                }
                catch (Exception ex)
                {
                    if (client != null) client.Dispose();
                    string message = ex.Message;
                    Ui(delegate
                    {
                        _connecting = false;
                        _btnConnect.Enabled = true;
                        SetStatus("No se pudo conectar con " + host + ": " + message);
                        _video.SetMessage("Sin conexión\n\nComprueba el anclaje USB, la IP WiFi y la clave");
                        UpdateUiEnabled();
                    });
                }
            });
        }

        void OnConnected(CamClient client, string host, Dictionary<string, object> caps)
        {
            _connecting = false;
            _client = client;
            _connected = true;
            int generation = ++_generation;
            _txtHost.Text = host;
            _rotationUserSet = false;

            _suppress = true;
            try
            {
                _mirror = Json.Str(caps, "camera", "back") == "front";
                _chkMirror.Checked = _mirror;
            }
            finally
            {
                _suppress = false;
            }

            ApplyCaps(caps);
            _video.SetImage(null);
            _video.SetMessage("Esperando vídeo…");
            SetStatus("Conectado a " + host);
            UpdateUiEnabled();
            PostControl("resize=1", false);

            _streamThread = new Thread(delegate() { StreamLoop(generation); });
            _streamThread.IsBackground = true;
            _streamThread.Start();
        }

        void Disconnect()
        {
            if (!_connected && _client == null) return;
            _connected = false;
            _generation++;
            StopRecording(false);

            HttpResponseMessage response = _streamResponse;
            _streamResponse = null;
            if (response != null)
            {
                try { response.Dispose(); } catch (Exception) { }
            }

            CamClient client = _client;
            _client = null;
            if (client != null) client.Dispose();

            _caps = null;
            _video.SetImage(null);
            _video.SetMessage("Desconectado\n\nPulsa Conectar para volver a enlazar");
            if (_virtualCamera != null)
            {
                _virtualCamera.ShowPlaceholder("Conecta el móvil y pulsa Conectar");
            }
            _txtHost.Enabled = true;
            _lblStats.Text = "—";
            _statsStatus.Text = "";
            UpdateUiEnabled();
            SetStatus("Desconectado");
        }

        // --------------------------------------------------------------- vídeo

        void StreamLoop(int generation)
        {
            while (_connected && generation == _generation)
            {
                HttpClientHandler streamHandler = new HttpClientHandler();
                streamHandler.UseProxy = false;
                streamHandler.AllowAutoRedirect = false;
                HttpClient http = new HttpClient(streamHandler);
                http.Timeout = Timeout.InfiniteTimeSpan;
                HttpResponseMessage response = null;
                try
                {
                    CamClient client = _client;
                    if (client == null) break;
                    if (!string.IsNullOrEmpty(client.Authorization))
                    {
                        http.DefaultRequestHeaders.TryAddWithoutValidation(
                                "Authorization", client.Authorization);
                    }
                    response = http.GetAsync(client.Url("/stream.mjpg"),
                            HttpCompletionOption.ResponseHeadersRead).Result;
                    response.EnsureSuccessStatusCode();
                    _streamResponse = response;
                    using (Stream stream = response.Content.ReadAsStreamAsync().Result)
                    {
                        MjpegReader reader = new MjpegReader(stream);
                        while (_connected && generation == _generation)
                        {
                            byte[] frame = reader.ReadFrame();
                            if (frame == null) break;
                            OnFrame(frame, generation);
                        }
                    }
                }
                catch (Exception) { }
                finally
                {
                    _streamResponse = null;
                    if (response != null)
                    {
                        try { response.Dispose(); } catch (Exception) { }
                    }
                    http.Dispose();
                }

                if (!_connected || generation != _generation) break;
                Ui(delegate { if (_connected) SetStatus("Reconectando con el móvil…"); });
                Thread.Sleep(800);
            }
        }

        void OnFrame(byte[] jpeg, int generation)
        {
            if (!_connected || generation != _generation) return;
            try
            {
                Bitmap bitmap = ImgUtil.Decode(jpeg);
                ImgUtil.Orient(bitmap, _rotation, _mirror);
                VirtualCamera virtualCamera = _virtualCamera;
                if (virtualCamera != null)
                {
                    try { virtualCamera.Feed(bitmap); }
                    catch (Exception) { }
                }
                _video.SetImage(bitmap);

                Recorder recorder = _recorder;
                if (recorder != null) recorder.Add(jpeg);

                _framesThisSecond++;
                _bytesThisSecond += jpeg.Length;
                if (_fpsWatch.ElapsedMilliseconds >= 1000)
                {
                    int fps = _framesThisSecond;
                    long kbps = _bytesThisSecond * 8L / 1000L;
                    _framesThisSecond = 0;
                    _bytesThisSecond = 0;
                    _fpsWatch.Restart();
                    Dictionary<string, object> caps = _caps;
                    string size = Json.Str(caps, "size", "");
                    Ui(delegate
                    {
                        int target = TargetKbps();
                        string warning = "";
                        if (_chkSave.Checked && target > 0 && kbps > target * 1.25)
                        {
                            warning = " · límite no alcanzado";
                        }
                        _lblStats.Text = fps + " fps · " + kbps + " kbps" + warning + "\n"
                                + size + " · objetivo " + KbpsLabel();
                        _statsStatus.Text = fps + " fps · " + kbps + " kbps" + warning + " · " + size;
                    });
                }
            }
            catch (Exception) { }
        }

        void OnVideoFocus(object sender, FocusEventArgs e)
        {
            if (!_connected) return;
            double u = e.U;
            double v = e.V;
            if (_mirror) u = 1 - u;
            int rotation = _rotation % 360;
            double su;
            double sv;
            if (rotation == 90) { su = v; sv = 1 - u; }
            else if (rotation == 180) { su = 1 - u; sv = 1 - v; }
            else if (rotation == 270) { su = 1 - v; sv = u; }
            else { su = u; sv = v; }
            SetStatus("Enfocando…");
            PostControl("af=" + Json.F(su) + "," + Json.F(sv), true);
        }

        // --------------------------------------------------------------- caps

        void ApplyCaps(Dictionary<string, object> caps)
        {
            if (caps == null) return;
            _caps = caps;
            bool previousSuppress = _suppress;
            _suppress = true;
            try
            {
                _maxZoom = Math.Max(1, Json.Num(caps, "maxZoom", 1));
                _focusMax = Math.Max(0, Json.Num(caps, "focusMax", 0));
                _torchAvailable = Json.Bool(caps, "torchAvailable", false);
                _evStep = Json.Num(caps, "evStep", 1);
                if (_evStep <= 0) _evStep = 1;
                _evMin = Json.Num(caps, "evMin", 0);
                _evMax = Json.Num(caps, "evMax", 0);
                _isoMin = Json.Num(caps, "isoMin", 100);
                _isoMax = Json.Num(caps, "isoMax", 3200);
                if (_isoMax <= _isoMin) _isoMax = _isoMin + 1;
                _shutterMinUs = Math.Max(1, Json.Num(caps, "shutterMinUs", 30));
                _shutterMaxUs = Math.Max(_shutterMinUs + 1, Json.Num(caps, "shutterMaxUs", 500000));

                int orientation = (int)Json.Num(caps, "sensorOrientation", _sensorOrientation);
                if (orientation > 0) _sensorOrientation = orientation;
                if (!_rotationUserSet)
                {
                    _rotation = _sensorOrientation % 360;
                    int index = (_rotation / 90) % 4;
                    if (index >= 0 && index < _cmbRotation.Items.Count) _cmbRotation.SelectedIndex = index;
                }

                List<object> cameras = Json.Items(caps, "cameras");
                _cmbCamera.Items.Clear();
                foreach (object cameraObject in cameras)
                {
                    Dictionary<string, object> camera = cameraObject as Dictionary<string, object>;
                    if (camera == null) continue;
                    string id = Json.Str(camera, "id", "");
                    string label = Json.Str(camera, "label", "Cámara " + id);
                    if (id.Length > 0) _cmbCamera.Items.Add(new NamedItem(id, label));
                }
                if (_cmbCamera.Items.Count == 0)
                {
                    string legacyCamera = Json.Str(caps, "camera", "back");
                    _cmbCamera.Items.Add(new NamedItem("back", "Trasera"));
                    _cmbCamera.Items.Add(new NamedItem("front", "Frontal"));
                    _cmbCamera.SelectedIndex = legacyCamera == "front" ? 1 : 0;
                }
                else
                {
                    string currentId = Json.Str(caps, "cameraId", "");
                    for (int i = 0; i < _cmbCamera.Items.Count; i++)
                    {
                        NamedItem item = (NamedItem)_cmbCamera.Items[i];
                        if (item.Name == currentId)
                        {
                            _cmbCamera.SelectedIndex = i;
                            break;
                        }
                    }
                    if (_cmbCamera.SelectedIndex < 0) _cmbCamera.SelectedIndex = 0;
                }

                List<string> sizes = Json.Arr(caps, "sizes");
                if (sizes.Count > 0)
                {
                    string current = Json.Str(caps, "size", "");
                    _cmbSize.Items.Clear();
                    foreach (string size in sizes) _cmbSize.Items.Add(size);
                    int index = _cmbSize.Items.IndexOf(current);
                    if (index >= 0) _cmbSize.SelectedIndex = index;
                    else if (_cmbSize.Items.Count > 0) _cmbSize.SelectedIndex = 0;
                }

                _chkTorch.Checked = Json.Bool(caps, "torch", false);
                _chkTorch.Enabled = _torchAvailable;

                List<string> fpsOptions = Json.Arr(caps, "fpsOptions");
                if (fpsOptions.Count == 0) fpsOptions.Add("30");
                _cmbFps.Items.Clear();
                foreach (string value in fpsOptions)
                {
                    int parsed;
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                    {
                        _cmbFps.Items.Add(new NamedItem(value, parsed + " fps"));
                    }
                }
                int fps = (int)Json.Num(caps, "fps", 30);
                for (int i = 0; i < _cmbFps.Items.Count; i++)
                {
                    NamedItem item = (NamedItem)_cmbFps.Items[i];
                    if (item.Name == fps.ToString(CultureInfo.InvariantCulture))
                    {
                        _cmbFps.SelectedIndex = i;
                        break;
                    }
                }
                if (_cmbFps.SelectedIndex < 0 && _cmbFps.Items.Count > 0) _cmbFps.SelectedIndex = 0;
                _fpsNote = Json.Str(caps, "fpsNote", "");
                _lblFpsNote.Text = _fpsNote == null ? "" : _fpsNote;

                _chkSave.Checked = Json.Bool(caps, "qualityAuto", true);
                SelectKbps((int)Json.Num(caps, "targetKbps", 8000));

                _trkQuality.Value = Clamp((int)Json.Num(caps, "quality", 65),
                        _trkQuality.Minimum, _trkQuality.Maximum);
                _trkZoom.Value = ToUnit(Json.Num(caps, "zoom", 1), 1, _maxZoom);

                bool focusAuto = Json.Bool(caps, "focusAuto", true);
                _cmbFocus.SelectedIndex = focusAuto ? 0 : 1;
                _cmbFocus.Enabled = _focusMax > 0;
                _trkFocus.Value = ToUnit(Json.Num(caps, "focusDist", 0), 0, _focusMax);
                _trkFocus.Enabled = !focusAuto && _focusMax > 0;

                bool expAuto = Json.Bool(caps, "expAuto", true);
                _cmbExposure.SelectedIndex = expAuto ? 0 : 1;
                int minSteps = (int)Math.Floor(_evMin / _evStep - 0.0001);
                int maxSteps = (int)Math.Ceiling(_evMax / _evStep + 0.0001);
                SetTrackRange(_trkEv, minSteps, maxSteps);
                _trkEv.Value = Clamp((int)Math.Round(Json.Num(caps, "ev", 0) / _evStep), minSteps, maxSteps);
                _trkEv.Enabled = expAuto;
                _trkIso.Value = ToUnit(Json.Num(caps, "iso", 400), _isoMin, _isoMax);
                _trkIso.Enabled = !expAuto;
                _trkShutter.Value = ToLog(Json.Num(caps, "shutterUs", 33333), _shutterMinUs, _shutterMaxUs);
                _trkShutter.Enabled = !expAuto;

                List<string> whiteBalance = Json.Arr(caps, "wbModes");
                if (whiteBalance.Count > 0)
                {
                    string currentWb = Json.Str(caps, "wb", "auto");
                    _cmbWb.Items.Clear();
                    foreach (string mode in whiteBalance) _cmbWb.Items.Add(new NamedItem(mode, WbLabel(mode)));
                    for (int i = 0; i < _cmbWb.Items.Count; i++)
                    {
                        NamedItem item = (NamedItem)_cmbWb.Items[i];
                        if (item.Name == currentWb)
                        {
                            _cmbWb.SelectedIndex = i;
                            break;
                        }
                    }
                    if (_cmbWb.SelectedIndex < 0) _cmbWb.SelectedIndex = 0;
                }

                string error = Json.Str(caps, "error", null);
                if (!string.IsNullOrEmpty(error)) SetStatus("Aviso del móvil: " + error);

                UpdateLabels();
            }
            finally
            {
                _suppress = previousSuppress;
            }
            UpdateUiEnabled();
        }

        // ------------------------------------------------------------ controles

        void OnCameraChanged(object sender, EventArgs e)
        {
            if (_suppress || !_connected) return;
            NamedItem item = _cmbCamera.SelectedItem as NamedItem;
            if (item == null) return;
            _cmbCamera.Enabled = false;
            SetStatus("Cambiando a " + item.Label + "…");
            PostControl("camera=" + item.Name, true);
        }

        void OnSizeChanged(object sender, EventArgs e)
        {
            if (_suppress || !_connected) return;
            string size = _cmbSize.SelectedItem as string;
            if (string.IsNullOrEmpty(size)) return;
            _cmbSize.Enabled = false;
            PostControl("size=" + size, true);
        }

        void OnFpsChanged(object sender, EventArgs e)
        {
            if (_suppress || !_connected) return;
            NamedItem item = _cmbFps.SelectedItem as NamedItem;
            if (item == null) return;
            SetStatus("Solicitando " + item.Label + "…");
            PostControl("fps=" + item.Name, true);
        }

        void OnSaveChanged(object sender, EventArgs e)
        {
            if (_suppress || !_connected) return;
            UpdateLabels();
            UpdateUiEnabled();
            PostControl("auto=" + (_chkSave.Checked ? "1" : "0"), true);
        }

        void OnKbpsChanged(object sender, EventArgs e)
        {
            if (_suppress || !_connected) return;
            NamedItem item = _cmbKbps.SelectedItem as NamedItem;
            if (item == null) return;
            PostControl("target_kbps=" + item.Name, false);
            UpdateLabels();
            SetStatus("Límite de datos: " + item.Label);
        }

        void OnFocusModeChanged(object sender, EventArgs e)
        {
            if (_suppress || !_connected) return;
            UpdateUiEnabled();
            PostControl("focus=" + (_cmbFocus.SelectedIndex == 1 ? "manual" : "auto"), true);
        }

        void OnExposureModeChanged(object sender, EventArgs e)
        {
            if (_suppress || !_connected) return;
            UpdateUiEnabled();
            PostControl("exp=" + (_cmbExposure.SelectedIndex == 1 ? "manual" : "auto"), true);
        }

        void OnRotationChanged(object sender, EventArgs e)
        {
            if (_suppress) return;
            _rotationUserSet = true;
            _rotation = _cmbRotation.SelectedIndex * 90;
        }

        void OnMirrorChanged(object sender, EventArgs e)
        {
            if (_suppress) return;
            _mirror = _chkMirror.Checked;
        }

        void ScheduleApply()
        {
            if (_suppress || !_connected) return;
            _applyTimer.Stop();
            _applyTimer.Start();
        }

        void OnApplyTick(object sender, EventArgs e)
        {
            _applyTimer.Stop();
            if (_connected) PostControl(SettingsQuery(), false);
        }

        void OnCapsTick(object sender, EventArgs e)
        {
            if (!_connected || _capsFetching) return;
            CamClient client = _client;
            if (client == null) return;
            _capsFetching = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                Dictionary<string, object> caps = null;
                try { caps = client.Caps(); } catch (Exception) { }
                Dictionary<string, object> result = caps;
                Ui(delegate
                {
                    _capsFetching = false;
                    if (_connected && result != null) ApplyRuntimeCaps(result);
                });
            });
        }

        void ApplyRuntimeCaps(Dictionary<string, object> caps)
        {
            _caps = caps;
            string newSize = Json.Str(caps, "size", "");
            string selected = _cmbSize.SelectedItem as string;
            if (newSize.Length > 0 && newSize != selected)
            {
                bool previousSuppress = _suppress;
                _suppress = true;
                try
                {
                    int index = _cmbSize.Items.IndexOf(newSize);
                    if (index >= 0) _cmbSize.SelectedIndex = index;
                }
                finally
                {
                    _suppress = previousSuppress;
                }
                SetStatus("Resolución ajustada a " + newSize + " para respetar el límite de datos.");
            }
        }

        string SettingsQuery()
        {
            StringBuilder query = new StringBuilder();
            query.Append("zoom=").Append(Json.F(ZoomValue()));
            query.Append("&torch=").Append(_chkTorch.Checked ? "1" : "0");
            if (_cmbFocus.SelectedIndex == 1)
            {
                query.Append("&focus=manual&focus_dist=").Append(Json.F(FocusValue()));
            }
            else
            {
                query.Append("&focus=auto");
            }
            if (_cmbExposure.SelectedIndex == 1)
            {
                query.Append("&exp=manual");
                query.Append("&iso=").Append(IsoValue().ToString(CultureInfo.InvariantCulture));
                query.Append("&shutter_us=").Append(ShutterUs().ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                query.Append("&exp=auto&ev=").Append(Json.F(EvValue()));
            }
            NamedItem wb = _cmbWb.SelectedItem as NamedItem;
            if (wb != null) query.Append("&wb=").Append(wb.Name);
            NamedItem fps = _cmbFps.SelectedItem as NamedItem;
            if (fps != null) query.Append("&fps=").Append(fps.Name);
            query.Append("&auto=").Append(_chkSave.Checked ? "1" : "0");
            NamedItem kbps = _cmbKbps.SelectedItem as NamedItem;
            if (kbps != null) query.Append("&target_kbps=").Append(kbps.Name);
            query.Append("&resize=").Append(_recording ? "0" : "1");
            query.Append("&quality=").Append(_trkQuality.Value);
            return query.ToString();
        }

        void PostControl(string query, bool refresh)
        {
            if (!_connected || _client == null) return;
            lock (_sendGate)
            {
                _pendingQuery = query;
                _pendingRefresh = refresh;
                _pendingGeneration = _generation;
            }
            _sendEvent.Set();
        }

        void SenderLoop()
        {
            while (_senderRun)
            {
                _sendEvent.WaitOne(250);
                if (!_senderRun) break;
                string query;
                bool refresh;
                int generation;
                lock (_sendGate)
                {
                    query = _pendingQuery;
                    _pendingQuery = null;
                    refresh = _pendingRefresh;
                    _pendingRefresh = false;
                    generation = _pendingGeneration;
                }
                if (query == null) continue;
                CamClient client = _client;
                if (client == null || !_connected || generation != _generation) continue;
                try
                {
                    Dictionary<string, object> caps = client.Control(query);
                    if (refresh)
                    {
                        Ui(delegate
                        {
                            if (_connected && generation == _generation) ApplyCaps(caps);
                        });
                    }
                }
                catch (Exception ex)
                {
                    string message = ex.Message;
                    if (_connected)
                    {
                        Ui(delegate
                        {
                            SetStatus("Error al aplicar el control: " + message);
                            UpdateUiEnabled();
                        });
                    }
                }
            }
        }

        // -------------------------------------------------------------- acciones

        void Snapshot()
        {
            if (!_connected) return;
            Bitmap bitmap = _video.Snapshot();
            if (bitmap == null)
            {
                SetStatus("Todavía no hay imagen para guardar.");
                return;
            }
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "bobcam");
            string path = Path.Combine(folder, "bobcam_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".jpg");
            try { Directory.CreateDirectory(folder); }
            catch (Exception ex)
            {
                bitmap.Dispose();
                SetStatus("No se pudo crear la carpeta de fotos: " + ex.Message);
                return;
            }
            _lastFolder = folder;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    using (FileStream stream = new FileStream(path, FileMode.Create, FileAccess.Write))
                    {
                        ImgUtil.SaveJpeg(bitmap, stream, 95);
                    }
                    Ui(delegate { SetStatus("Foto guardada: " + path); });
                }
                catch (Exception ex)
                {
                    string message = ex.Message;
                    Ui(delegate { SetStatus("No se pudo guardar la foto: " + message); });
                }
                finally
                {
                    bitmap.Dispose();
                }
            });
        }

        void ToggleRecording()
        {
            if (!_connected) return;
            if (_recording)
            {
                StopRecording(true);
                return;
            }
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "bobcam");
            try { Directory.CreateDirectory(folder); }
            catch (Exception ex)
            {
                SetStatus("No se pudo crear la carpeta de vídeos: " + ex.Message);
                return;
            }
            string path = Path.Combine(folder, "bobcam_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".avi");
            _recorder = new Recorder(path, _rotation, _mirror);
            _recording = true;
            _lastFolder = folder;
            PostControl("resize=0", false);
            UpdateUiEnabled();
            SetStatus("Grabando vídeo… " + path);
        }

        void StopRecording(bool announce)
        {
            Recorder recorder = _recorder;
            _recorder = null;
            string message = null;
            if (recorder != null)
            {
                recorder.Stop();
                string error = recorder.Error;
                if (announce)
                {
                    message = string.IsNullOrEmpty(error)
                            ? "Vídeo guardado: " + recorder.Path
                            : "Vídeo guardado con avisos: " + error;
                }
            }
            _recording = false;
            UpdateUiEnabled();
            PostControl("resize=1", false);
            if (message != null) SetStatus(message);
        }

        void OpenFolder()
        {
            try
            {
                string folder = _lastFolder;
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                {
                    folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "bobcam");
                    Directory.CreateDirectory(folder);
                    _lastFolder = folder;
                }
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                SetStatus("No se pudo abrir la carpeta: " + ex.Message);
            }
        }

        void ToggleFullscreen()
        {
            _fullscreen = !_fullscreen;
            if (_fullscreen)
            {
                _previousState = WindowState;
                _previousBorder = FormBorderStyle;
                _toolbar.Visible = false;
                _side.Visible = false;
                _status.Visible = false;
                FormBorderStyle = FormBorderStyle.None;
                WindowState = FormWindowState.Maximized;
            }
            else
            {
                FormBorderStyle = _previousBorder;
                WindowState = _previousState;
                _toolbar.Visible = true;
                _side.Visible = true;
                _status.Visible = true;
            }
        }

        // --------------------------------------------------------------- estado

        void UpdateUiEnabled()
        {
            bool on = _connected;
            _side.Enabled = on;
            _txtHost.Enabled = !on && !_connecting;
            _btnConnect.Enabled = !_connecting;
            _btnConnect.Text = on ? "Desconectar" : "Conectar";
            _btnShot.Enabled = on;
            _btnRec.Enabled = on;
            _btnRec.Text = _recording ? "Detener vídeo" : "Grabar";
            _btnRec.ForeColor = _recording ? Color.Firebrick : SystemColors.ControlText;

            _lblConn.Text = on ? "Conectado" : "Sin conexión";
            _lblConn.ForeColor = on ? Color.FromArgb(0, 130, 85) : Color.DimGray;

            if (on)
            {
                bool focusManual = _cmbFocus.SelectedIndex == 1 && _focusMax > 0;
                bool exposureManual = _cmbExposure.SelectedIndex == 1;
                _cmbFocus.Enabled = _focusMax > 0;
                _trkFocus.Enabled = focusManual;
                _trkEv.Enabled = !exposureManual;
                _trkIso.Enabled = exposureManual;
                _trkShutter.Enabled = exposureManual;
                _chkTorch.Enabled = _torchAvailable;

                _cmbCamera.Enabled = !_recording;
                _cmbSize.Enabled = !_recording;
                _cmbRotation.Enabled = !_recording;
                _chkMirror.Enabled = !_recording;
                _cmbFps.Enabled = !_recording && _cmbFps.Items.Count > 1;
                _chkSave.Enabled = true;
                _cmbKbps.Enabled = _chkSave.Checked;
                _trkQuality.Enabled = !_chkSave.Checked;
                _lblFpsNote.Visible = !string.IsNullOrEmpty(_fpsNote);
            }
            else
            {
                _lblFpsNote.Visible = false;
            }
        }

        void UpdateLabels()
        {
            if (_chkSave.Checked)
            {
                _lblQuality.Text = "Calidad automática · objetivo " + KbpsLabel();
            }
            else
            {
                _lblQuality.Text = "Calidad JPEG: " + _trkQuality.Value;
            }
            _lblZoom.Text = "Zoom: " + ZoomValue().ToString("0.0", CultureInfo.InvariantCulture) + "×";
            _lblFocusDist.Text = "Distancia: " + FocusText(FocusValue());
            _lblEv.Text = "Compensación: "
                    + EvValue().ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + " EV";
            _lblIso.Text = "ISO: " + IsoValue().ToString(CultureInfo.InvariantCulture);
            _lblShutter.Text = "Obturador: " + ShutterText(ShutterUs());
        }

        string KbpsLabel()
        {
            NamedItem item = _cmbKbps.SelectedItem as NamedItem;
            return item == null ? "—" : item.Label;
        }

        int TargetKbps()
        {
            NamedItem item = _cmbKbps.SelectedItem as NamedItem;
            int value;
            if (item != null && int.TryParse(item.Name, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out value))
            {
                return value;
            }
            return 0;
        }

        double ZoomValue()
        {
            if (_maxZoom <= 1) return 1;
            return FromUnit(_trkZoom.Value, 1, _maxZoom);
        }

        double FocusValue()
        {
            if (_focusMax <= 0) return 0;
            return FromUnit(_trkFocus.Value, 0, _focusMax);
        }

        double EvValue()
        {
            double value = _trkEv.Value * _evStep;
            if (value < _evMin) value = _evMin;
            if (value > _evMax) value = _evMax;
            return value;
        }

        int IsoValue()
        {
            int value = (int)Math.Round(FromUnit(_trkIso.Value, _isoMin, _isoMax));
            return Clamp(value, (int)_isoMin, (int)_isoMax);
        }

        long ShutterUs()
        {
            double value = FromLog(_trkShutter.Value, _shutterMinUs, _shutterMaxUs);
            long microseconds = (long)Math.Round(value);
            return Math.Max(1, microseconds);
        }

        static double FromUnit(int slider, double min, double max)
        {
            if (max <= min) return min;
            return min + (max - min) * slider / 1000.0;
        }

        static int ToUnit(double value, double min, double max)
        {
            if (max <= min) return 0;
            double t = (value - min) / (max - min);
            if (t < 0) t = 0;
            if (t > 1) t = 1;
            return (int)Math.Round(t * 1000);
        }

        static double FromLog(int slider, double min, double max)
        {
            if (min <= 0) min = 1;
            if (max <= min) return min;
            return min * Math.Pow(max / min, slider / 1000.0);
        }

        static int ToLog(double value, double min, double max)
        {
            if (min <= 0) min = 1;
            if (max <= min) return 0;
            if (value <= min) return 0;
            if (value >= max) return 1000;
            return (int)Math.Round(Math.Log(value / min) / Math.Log(max / min) * 1000);
        }

        static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        static void SetTrackRange(TrackBar bar, int min, int max)
        {
            if (max <= min) max = min + 1;
            try
            {
                if (min > bar.Maximum)
                {
                    bar.Maximum = max;
                    bar.Minimum = min;
                }
                else
                {
                    bar.Minimum = min;
                    bar.Maximum = max;
                }
                if (bar.Value < min) bar.Value = min;
                else if (bar.Value > max) bar.Value = max;
            }
            catch (Exception) { }
        }

        void SelectKbps(int target)
        {
            if (_cmbKbps.Items.Count == 0) return;
            int bestIndex = 0;
            int bestDiff = int.MaxValue;
            for (int i = 0; i < _cmbKbps.Items.Count; i++)
            {
                NamedItem item = (NamedItem)_cmbKbps.Items[i];
                int value;
                if (!int.TryParse(item.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) continue;
                int diff = Math.Abs(value - target);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    bestIndex = i;
                }
            }
            _cmbKbps.SelectedIndex = bestIndex;
        }

        static string FocusText(double diopters)
        {
            if (diopters < 0.02) return "∞";
            double meters = 1.0 / diopters;
            if (meters >= 1.0) return meters.ToString("0.0", CultureInfo.InvariantCulture) + " m";
            return Math.Round(meters * 100).ToString(CultureInfo.InvariantCulture) + " cm";
        }

        static string ShutterText(long microseconds)
        {
            double seconds = microseconds / 1000000.0;
            if (seconds >= 1.0) return seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
            double inverse = 1.0 / seconds;
            return "1/" + Math.Round(inverse).ToString(CultureInfo.InvariantCulture) + " s";
        }

        static string WbLabel(string name)
        {
            switch (name)
            {
                case "auto": return "Automático";
                case "incandescent": return "Incandescente";
                case "fluorescent": return "Fluorescente";
                case "warm_fluorescent": return "Fluorescente cálido";
                case "daylight": return "Luz de día";
                case "cloudy": return "Nublado";
                case "twilight": return "Crepúsculo";
                case "shade": return "Sombra";
                default: return name;
            }
        }

        void SetStatus(string text)
        {
            _statusLabel.Text = text;
        }

        void Ui(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(action); }
            catch (Exception) { }
        }

        void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F11)
            {
                ToggleFullscreen();
                e.SuppressKeyPress = true;
                return;
            }
            if (e.KeyCode == Keys.Escape && _fullscreen)
            {
                ToggleFullscreen();
                e.SuppressKeyPress = true;
                return;
            }
            if (_txtHost.Focused) return;
            if (e.KeyCode == Keys.Space)
            {
                Snapshot();
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.R && !e.Control)
            {
                ToggleRecording();
                e.SuppressKeyPress = true;
            }
        }

        void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            _closing = true;
            Disconnect();
            if (_virtualCamera != null) _virtualCamera.Dispose();
            _senderRun = false;
            _sendEvent.Set();
            if (_sendThread != null) _sendThread.Join(800);
            _applyTimer.Stop();
            _applyTimer.Dispose();
            _capsTimer.Stop();
            _capsTimer.Dispose();
        }
    }
}
