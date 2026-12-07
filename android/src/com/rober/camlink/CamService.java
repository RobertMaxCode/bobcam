package com.rober.camlink;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.ServiceInfo;
import android.os.Build;
import android.os.IBinder;

import java.security.SecureRandom;

/** Mantiene cámara y servidor vivos aunque la pantalla se apague o se cambie de app. */
public class CamService extends Service {
    public static final int PORT = 4799;
    public static final String ACTION_STOP = "com.rober.camlink.STOP";
    public static volatile boolean running;
    public static volatile String error;

    private static final String CHANNEL = "camlink";
    private static final String PREFS = "bobcam";

    private CameraController camera;
    private CamServer server;

    /** Clave de acceso a la API; se genera una vez y se guarda en la app. */
    public static synchronized String accessToken(Context context) {
        SharedPreferences prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
        String token = prefs.getString("token", null);
        if (token == null || token.length() < 8) {
            String alphabet = "abcdefghjkmnpqrstuvwxyz23456789";
            SecureRandom random = new SecureRandom();
            StringBuilder sb = new StringBuilder(12);
            for (int i = 0; i < 12; i++) {
                sb.append(alphabet.charAt(random.nextInt(alphabet.length())));
            }
            token = sb.toString();
            prefs.edit().putString("token", token).apply();
        }
        return token;
    }

    @Override
    public void onCreate() {
        super.onCreate();
        running = true;
        createChannel();
        camera = new CameraController(this);
        server = new CamServer(camera, accessToken(this));
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent != null && ACTION_STOP.equals(intent.getAction())) {
            stopSelf();
            return START_NOT_STICKY;
        }
        try {
            startForegroundInternal();
        } catch (Exception e) {
            error = "No se pudo activar el servicio en primer plano: " + e.getMessage();
            running = false;
            stopSelf();
            return START_NOT_STICKY;
        }
        if (!server.isRunning()) {
            try {
                server.start();
                error = null;
            } catch (Exception e) {
                error = "No se pudo abrir el puerto " + PORT + ": " + e.getMessage();
            }
            new Thread(new Runnable() {
                public void run() { camera.start(); }
            }, "camlink-camera-start").start();
        }
        return START_NOT_STICKY;
    }

    private void startForegroundInternal() {
        Intent open = new Intent(this, MainActivity.class);
        int piFlags = PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE;
        PendingIntent content = PendingIntent.getActivity(this, 0, open, piFlags);
        Intent stop = new Intent(this, CamService.class).setAction(ACTION_STOP);
        PendingIntent stopIntent = PendingIntent.getService(this, 1, stop, piFlags);

        Notification.Builder b = new Notification.Builder(this, CHANNEL)
                .setSmallIcon(R.drawable.ic_stat_camera)
                .setContentTitle("bobcam activo")
                .setContentText("Cámara disponible en el puerto " + PORT + " por USB o WiFi")
                .setContentIntent(content)
                .setOngoing(true)
                .addAction(android.R.drawable.ic_menu_close_clear_cancel, "Detener", stopIntent);
        if (Build.VERSION.SDK_INT >= 29) {
            startForeground(1, b.build(), ServiceInfo.FOREGROUND_SERVICE_TYPE_CAMERA);
        } else {
            startForeground(1, b.build());
        }
    }

    private void createChannel() {
        NotificationManager nm = (NotificationManager) getSystemService(NOTIFICATION_SERVICE);
        NotificationChannel ch = new NotificationChannel(CHANNEL, "bobcam",
                NotificationManager.IMPORTANCE_LOW);
        ch.setDescription("Servidor de cámara por USB o WiFi");
        nm.createNotificationChannel(ch);
    }

    @Override
    public void onDestroy() {
        if (server != null) server.stop();
        if (camera != null) camera.stop();
        running = false;
        super.onDestroy();
    }

    @Override
    public IBinder onBind(Intent intent) { return null; }
}
