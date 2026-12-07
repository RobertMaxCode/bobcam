package com.rober.camlink;

import android.Manifest;
import android.app.Activity;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.provider.Settings;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowManager;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.NetworkInterface;
import java.util.Collections;
import java.util.Enumeration;

/** Pantalla del móvil: arranca el servidor y enseña a conectar por USB o WiFi. */
public class MainActivity extends Activity {
    private static final int BG = 0xFF0B0F14;
    private static final int CARD = 0xFF121A22;
    private static final int TEXT = 0xFFE6EDF3;
    private static final int MUTED = 0xFF8B9AAB;
    private static final int ACCENT = 0xFF00D1B2;
    private static final int WARN = 0xFFFFB020;
    private static final int REQ_PERMS = 10;

    private TextView statusLine;
    private TextView ipsView;
    private TextView hintView;
    private Button startButton;
    private CheckBox keepOn;
    private final Handler handler = new Handler();
    private boolean autoStarted;
    private boolean userStopped;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        getWindow().setStatusBarColor(BG);
        getWindow().setNavigationBarColor(BG);
        buildUi();
        handler.post(refresh);
        if (!hasCameraPermission()) {
            requestPermissions(new String[]{Manifest.permission.CAMERA}, REQ_PERMS);
        } else {
            maybeAutoStart();
        }
    }

    @Override
    protected void onResume() {
        super.onResume();
        handler.removeCallbacks(refresh);
        handler.post(refresh);
        maybeAutoStart();
    }

    @Override
    protected void onDestroy() {
        handler.removeCallbacks(refresh);
        super.onDestroy();
    }

    private void buildUi() {
        ScrollView scroll = new ScrollView(this);
        scroll.setBackgroundColor(BG);
        setContentView(scroll);
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        int pad = dp(24);
        root.setPadding(pad, pad, pad, pad);
        scroll.addView(root, new ViewGroup.LayoutParams(-1, -2));

        TextView title = text("bobcam", 32, ACCENT, true);
        root.addView(title);
        root.addView(text("Cámara del móvil por cable USB o WiFi, sin depuración USB", 14, MUTED, false));

        String token = CamService.accessToken(this);

        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        GradientDrawable cardBg = new GradientDrawable();
        cardBg.setColor(CARD);
        cardBg.setCornerRadius(dp(16));
        card.setBackground(cardBg);
        int cp = dp(16);
        card.setPadding(cp, cp, cp, cp);
        LinearLayout.LayoutParams cardLp = new LinearLayout.LayoutParams(-1, -2);
        cardLp.topMargin = dp(24);
        root.addView(card, cardLp);

        statusLine = text("Servidor detenido", 18, TEXT, true);
        card.addView(statusLine);
        ipsView = text("", 13, MUTED, false);
        ipsView.setTypeface(Typeface.MONOSPACE);
        ipsView.setLineSpacing(dp(2), 1f);
        LinearLayout.LayoutParams ipsLp = new LinearLayout.LayoutParams(-1, -2);
        ipsLp.topMargin = dp(8);
        card.addView(ipsView, ipsLp);

        TextView keyView = text("Clave: " + token, 20, ACCENT, true);
        keyView.setTypeface(Typeface.MONOSPACE, Typeface.BOLD);
        keyView.setLetterSpacing(0.08f);
        LinearLayout.LayoutParams keyLp = new LinearLayout.LayoutParams(-1, -2);
        keyLp.topMargin = dp(12);
        card.addView(keyView, keyLp);
        card.addView(text("Escríbela en bobcam.exe la primera vez", 12, MUTED, false));

        startButton = new Button(this);
        startButton.setText("Iniciar servidor");
        startButton.setAllCaps(false);
        startButton.setTextSize(16);
        startButton.setTextColor(0xFF04100D);
        GradientDrawable btnBg = new GradientDrawable();
        btnBg.setColor(ACCENT);
        btnBg.setCornerRadius(dp(12));
        startButton.setBackground(btnBg);
        LinearLayout.LayoutParams startLp = new LinearLayout.LayoutParams(-1, dp(52));
        startLp.topMargin = dp(20);
        root.addView(startButton, startLp);
        startButton.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { toggleServer(); }
        });

        Button tetherButton = new Button(this);
        tetherButton.setText("Abrir ajustes de anclaje USB");
        tetherButton.setAllCaps(false);
        tetherButton.setTextSize(15);
        tetherButton.setTextColor(TEXT);
        GradientDrawable tetherBg = new GradientDrawable();
        tetherBg.setColor(0xFF23303D);
        tetherBg.setCornerRadius(dp(12));
        tetherButton.setBackground(tetherBg);
        LinearLayout.LayoutParams tetherLp = new LinearLayout.LayoutParams(-1, dp(48));
        tetherLp.topMargin = dp(10);
        root.addView(tetherButton, tetherLp);
        tetherButton.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) {
                try {
                    startActivity(new Intent("android.settings.TETHER_SETTINGS"));
                } catch (Exception e) {
                    try {
                        startActivity(new Intent(Settings.ACTION_WIRELESS_SETTINGS));
                    } catch (Exception ignored) { }
                }
            }
        });

        hintView = text("", 13, MUTED, false);
        hintView.setLineSpacing(dp(2), 1f);
        LinearLayout.LayoutParams hintLp = new LinearLayout.LayoutParams(-1, -2);
        hintLp.topMargin = dp(12);
        root.addView(hintView, hintLp);

        TextView section = text("CÓMO SE CONECTA", 12, MUTED, true);
        section.setLetterSpacing(0.08f);
        LinearLayout.LayoutParams sectionLp = new LinearLayout.LayoutParams(-1, -2);
        sectionLp.topMargin = dp(28);
        root.addView(section, sectionLp);

        TextView steps = text(
                "1. Copia la clave de arriba en bobcam.exe.\n\n"
                + "2. Por cable: conecta el móvil al PC y activa «Anclaje a red USB» "
                + "(Ajustes › Conexiones › Anclaje a red e internet). El PC lo detecta solo.\n\n"
                + "3. Por WiFi: conecta el móvil y el PC a la misma red y escribe en bobcam.exe "
                + "la IP WiFi que aparece arriba.\n\n"
                + "4. Pulsa Conectar. No hace falta activar la depuración USB.", 15, TEXT, false);
        steps.setLineSpacing(dp(2), 1f);
        LinearLayout.LayoutParams stepsLp = new LinearLayout.LayoutParams(-1, -2);
        stepsLp.topMargin = dp(8);
        root.addView(steps, stepsLp);

        keepOn = new CheckBox(this);
        keepOn.setText("Mantener la pantalla del móvil encendida");
        keepOn.setTextColor(TEXT);
        keepOn.setTextSize(14);
        keepOn.setChecked(true);
        LinearLayout.LayoutParams keepLp = new LinearLayout.LayoutParams(-1, -2);
        keepLp.topMargin = dp(20);
        root.addView(keepOn, keepLp);
        keepOn.setOnCheckedChangeListener(new android.widget.CompoundButton.OnCheckedChangeListener() {
            public void onCheckedChanged(android.widget.CompoundButton buttonView, boolean isChecked) {
                applyKeepScreenOn();
            }
        });

        TextView footer = text(
                "La lámpara, el zoom, el enfoque, la exposición y la grabación se controlan "
                + "desde bobcam en el ordenador. Las fotos y vídeos se guardan en el PC.",
                13, MUTED, false);
        footer.setLineSpacing(dp(2), 1f);
        LinearLayout.LayoutParams footerLp = new LinearLayout.LayoutParams(-1, -2);
        footerLp.topMargin = dp(20);
        root.addView(footer, footerLp);
    }

    private void toggleServer() {
        if (CamService.running) {
            userStopped = true;
            stopService(new Intent(this, CamService.class));
        } else if (!hasCameraPermission()) {
            requestCamera();
        } else {
            userStopped = false;
            startServer();
        }
        handler.post(refresh);
    }

    private void maybeAutoStart() {
        if (autoStarted || userStopped || CamService.running) return;
        if (!hasCameraPermission()) return;
        autoStarted = true;
        startServer();
        handler.post(refresh);
    }

    private void startServer() {
        Intent intent = new Intent(this, CamService.class);
        if (Build.VERSION.SDK_INT >= 26) startForegroundService(intent);
        else startService(intent);
    }

    private boolean hasCameraPermission() {
        return checkSelfPermission(Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED;
    }

    private void requestCamera() {
        if (Build.VERSION.SDK_INT >= 33) {
            requestPermissions(new String[]{Manifest.permission.CAMERA,
                    Manifest.permission.POST_NOTIFICATIONS}, REQ_PERMS);
        } else {
            requestPermissions(new String[]{Manifest.permission.CAMERA}, REQ_PERMS);
        }
    }

    @Override
    public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] grantResults) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == REQ_PERMS && hasCameraPermission()) {
            maybeAutoStart();
        }
        handler.post(refresh);
    }

    private final Runnable refresh = new Runnable() {
        public void run() {
            refreshStatus();
            handler.postDelayed(this, 1500);
        }
    };

    private void refreshStatus() {
        boolean running = CamService.running;
        String error = CamService.error;

        if (!hasCameraPermission()) {
            statusLine.setText("Falta el permiso de cámara");
            statusLine.setTextColor(WARN);
        } else if (running && error != null) {
            statusLine.setText("Servidor con avisos");
            statusLine.setTextColor(WARN);
        } else if (running) {
            statusLine.setText("Servidor activo · puerto " + CamService.PORT);
            statusLine.setTextColor(ACCENT);
        } else {
            statusLine.setText("Servidor detenido");
            statusLine.setTextColor(MUTED);
        }

        startButton.setText(running ? "Detener servidor" : "Iniciar servidor");

        StringBuilder sb = new StringBuilder();
        boolean usb = false;
        String wifiIp = null;
        try {
            Enumeration<NetworkInterface> nis = NetworkInterface.getNetworkInterfaces();
            while (nis.hasMoreElements()) {
                NetworkInterface ni = nis.nextElement();
                if (!ni.isUp() || ni.isLoopback()) continue;
                for (InetAddress addr : Collections.list(ni.getInetAddresses())) {
                    if (!(addr instanceof Inet4Address)) continue;
                    String name = ni.getName();
                    String ip = addr.getHostAddress();
                    if (ip == null || ip.startsWith("0.")) continue;
                    boolean wifi = name.startsWith("wlan");
                    if (!(wifi || name.startsWith("rndis") || name.startsWith("usb")
                            || name.startsWith("eth"))) {
                        continue;
                    }
                    if (wifi) wifiIp = ip;
                    else if (name.startsWith("rndis") || name.startsWith("usb")) usb = true;
                    sb.append(wifi ? "WiFi: " : "USB: ").append(ip)
                            .append(":").append(CamService.PORT).append("\n");
                }
            }
        } catch (Exception ignored) { }

        if (running) {
            if (error != null) sb.append("\n").append(error);
        } else {
            sb.setLength(0);
            if (!hasCameraPermission()) sb.append("Concede el permiso de cámara para empezar.");
            else sb.append("Pulsa Iniciar servidor para encender la cámara.");
        }
        ipsView.setText(sb.toString().trim());

        if (hintView != null) {
            if (!running) {
                hintView.setText("Pulsa Iniciar servidor para encender la cámara.");
            } else if (usb && wifiIp != null) {
                hintView.setText("Cable USB listo. Para WiFi, escribe la IP " + wifiIp + " y la clave en bobcam.exe.");
            } else if (usb) {
                hintView.setText("Cable USB listo. El PC puede conectarse con la clave.");
            } else if (wifiIp != null) {
                hintView.setText("WiFi listo: escribe la IP " + wifiIp + " y la clave en bobcam.exe.");
            } else {
                hintView.setText("Activa el anclaje USB o conecta el móvil a la misma WiFi que el PC.");
            }
            hintView.setTextColor((running && (usb || wifiIp != null)) ? ACCENT : MUTED);
        }

        applyKeepScreenOn();
    }

    private void applyKeepScreenOn() {
        if (CamService.running && keepOn != null && keepOn.isChecked()) {
            getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        } else {
            getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        }
    }

    private TextView text(String value, int sizeSp, int color, boolean bold) {
        TextView t = new TextView(this);
        t.setText(value);
        t.setTextSize(sizeSp);
        t.setTextColor(color);
        if (bold) t.setTypeface(Typeface.DEFAULT_BOLD);
        return t;
    }

    private int dp(int value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }
}
