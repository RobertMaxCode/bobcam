package com.rober.camlink;

import android.content.Context;
import android.graphics.ImageFormat;
import android.graphics.Rect;
import android.graphics.YuvImage;
import android.hardware.camera2.CameraCaptureSession;
import android.hardware.camera2.CameraCharacteristics;
import android.hardware.camera2.CameraDevice;
import android.hardware.camera2.CameraManager;
import android.hardware.camera2.CaptureRequest;
import android.hardware.camera2.params.MeteringRectangle;
import android.hardware.camera2.params.StreamConfigurationMap;
import android.media.Image;
import android.media.ImageReader;
import android.os.Handler;
import android.os.HandlerThread;
import android.util.Range;
import android.util.Rational;
import android.util.Size;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.nio.ByteBuffer;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;

/**
 * Cámara2 -> YUV -> JPEG, servida por Frames. Los controles se aplican recreando la petición
 * repetida; cambiar de cámara o de resolución reabre la sesión.
 */
public class CameraController implements ImageReader.OnImageAvailableListener {
    private static final long NS_PER_SEC = 1000000000L;

    public final Frames frames = new Frames();

    private final CameraManager manager;
    private final HandlerThread camThread;
    private final HandlerThread imgThread;
    private final Handler camHandler;
    private final Object lock = new Object();

    private CameraDevice device;
    private CameraCaptureSession session;
    private ImageReader reader;
    private CameraCharacteristics chars;
    private String cameraId;
    private Size size;
    private String requestedSize;
    private int facing = CameraCharacteristics.LENS_FACING_BACK;
    private volatile String error;

    private volatile float zoom = 1f;
    private volatile boolean torch;
    private volatile boolean afManual;
    private volatile float focusDiopters;
    private volatile boolean expManual;
    private volatile float ev;
    private volatile int iso;
    private volatile long shutterNs;
    private volatile int awbMode = CaptureRequest.CONTROL_AWB_MODE_AUTO;
    private volatile int manualQuality = 65;
    private volatile int autoQuality = 45;
    private volatile boolean qualityAuto = true;
    private volatile int targetKbps = 8000;
    private volatile int fpsTarget = 60;
    private volatile boolean allowAutoResize = true;
    private volatile boolean resizePending;
    private volatile boolean autoSizeFloorReached;
    private volatile int lowQualityWindows;
    private volatile boolean resetRate;
    private long rateStartNs;
    private int rateFrames;
    private long rateBytes;
    private double smoothFps;
    private double smoothKbps;
    private Rect afRegion;
    private volatile Range<Integer> fpsRange;

    public CameraController(Context ctx) {
        this.manager = (CameraManager) ctx.getSystemService(Context.CAMERA_SERVICE);
        camThread = new HandlerThread("camlink-cam");
        imgThread = new HandlerThread("camlink-img");
        camThread.start();
        imgThread.start();
        camHandler = new Handler(camThread.getLooper());
    }

    public void start() {
        synchronized (lock) {
            if (device != null) return;
            try {
                openCameraLocked(null);
            } catch (Exception e) {
                error = message(e);
                closeLocked();
            }
        }
    }

    public void stop() {
        synchronized (lock) {
            closeLocked();
        }
        camThread.quitSafely();
        imgThread.quitSafely();
        frames.closeAll();
    }

    // ---------------------------------------------------------------- sesión

    private void openCameraLocked(String wantedId) throws Exception {
        closeLocked();

        String[] ids = manager.getCameraIdList();
        String chosenId = null;
        if (wantedId != null) {
            for (String id : ids) {
                if (id.equals(wantedId)) { chosenId = id; break; }
            }
        }
        if (chosenId == null) {
            for (String id : ids) {
                CameraCharacteristics c = manager.getCameraCharacteristics(id);
                Integer f = c.get(CameraCharacteristics.LENS_FACING);
                if (f != null && f == facing) { chosenId = id; break; }
            }
        }
        if (chosenId == null) {
            for (String id : ids) {
                CameraCharacteristics c = manager.getCameraCharacteristics(id);
                Integer f = c.get(CameraCharacteristics.LENS_FACING);
                if (f != null && f == CameraCharacteristics.LENS_FACING_BACK) { chosenId = id; break; }
            }
        }
        if (chosenId == null && ids.length > 0) chosenId = ids[0];
        if (chosenId == null) throw new Exception("No se encontró ninguna cámara");

        CameraCharacteristics best = manager.getCameraCharacteristics(chosenId);
        chars = best;
        cameraId = chosenId;
        Integer realFacing = best.get(CameraCharacteristics.LENS_FACING);
        if (realFacing != null) facing = realFacing;
        fpsRange = chooseFpsRange(fpsTarget);
        if (fpsRange == null && fpsTarget != 30) {
            fpsTarget = 30;
            fpsRange = chooseFpsRange(30);
        }
        if (fpsRange == null) fpsRange = anyFpsRange();
        resetRate = true;
        lowQualityWindows = 0;
        autoSizeFloorReached = false;

        Float fmax = best.get(CameraCharacteristics.LENS_INFO_MINIMUM_FOCUS_DISTANCE);
        if (focusDiopters <= 0f && fmax != null && fmax > 0f) {
            focusDiopters = Math.min(1.0f, fmax);
        }
        Float maxZoom = best.get(CameraCharacteristics.SCALER_AVAILABLE_MAX_DIGITAL_ZOOM);
        float mz = maxZoom == null ? 1f : maxZoom;
        zoom = Math.max(1f, Math.min(mz, zoom));
        if (iso == 0 || shutterNs == 0) defaultManualExposureLocked();

        openDeviceLocked();
        chooseSizeLocked();
        openReaderLocked();
        startSessionLocked();
        error = null;
    }

    private String resolveCameraId(String value) {
        if (value == null) return null;
        try {
            String[] ids = manager.getCameraIdList();
            for (String id : ids) {
                if (id.equals(value)) return id;
            }
            int wanted = "front".equals(value) ? CameraCharacteristics.LENS_FACING_FRONT
                    : "back".equals(value) ? CameraCharacteristics.LENS_FACING_BACK : -1;
            if (wanted < 0) return null;
            for (String id : ids) {
                Integer f = manager.getCameraCharacteristics(id).get(CameraCharacteristics.LENS_FACING);
                if (f != null && f == wanted) return id;
            }
        } catch (Exception ignored) { }
        return null;
    }

    private void openDeviceLocked() throws Exception {
        final CountDownLatch latch = new CountDownLatch(1);
        final CameraDevice[] opened = new CameraDevice[1];
        final String[] failure = new String[1];
        CameraDevice.StateCallback callback = new CameraDevice.StateCallback() {
            public void onOpened(CameraDevice camera) {
                opened[0] = camera;
                latch.countDown();
            }
            public void onDisconnected(CameraDevice camera) {
                camera.close();
                failure[0] = "Cámara desconectada";
                latch.countDown();
            }
            public void onError(CameraDevice camera, int code) {
                camera.close();
                failure[0] = "Error de cámara (" + code + ")";
                latch.countDown();
            }
        };
        manager.openCamera(cameraId, callback, camHandler);
        if (!latch.await(6, TimeUnit.SECONDS)) throw new Exception("La cámara no responde");
        if (opened[0] == null) throw new Exception(failure[0] != null ? failure[0] : "No se pudo abrir la cámara");
        device = opened[0];
    }

    private List<Size> outputSizes() {
        List<Size> result = new ArrayList<Size>();
        if (chars == null) return result;
        StreamConfigurationMap map = chars.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP);
        if (map == null) return result;
        Size[] all = map.getOutputSizes(ImageFormat.YUV_420_888);
        if (all == null) return result;
        long maxArea = 1920L * 1080L;
        for (Size s : all) {
            long area = (long) s.getWidth() * s.getHeight();
            if (s.getWidth() < 320 || s.getHeight() < 240) continue;
            if (area > maxArea) continue;
            result.add(s);
        }
        Collections.sort(result, new Comparator<Size>() {
            public int compare(Size a, Size b) {
                return Long.compare((long) b.getWidth() * b.getHeight(), (long) a.getWidth() * a.getHeight());
            }
        });
        return result;
    }

    private void chooseSizeLocked() throws Exception {
        List<Size> sizes = outputSizes();
        if (sizes.isEmpty()) throw new Exception("La cámara no ofrece vídeo utilizable");
        Size chosen = null;
        if (requestedSize != null) {
            for (Size s : sizes) {
                if (requestedSize.equals(s.getWidth() + "x" + s.getHeight())) { chosen = s; break; }
            }
        }
        if (chosen == null) chosen = findSize(sizes, 1280, 720);
        if (chosen == null) chosen = findSize(sizes, 1920, 1080);
        if (chosen == null) {
            long limit = 1920L * 1080L;
            for (Size s : sizes) {
                if ((long) s.getWidth() * s.getHeight() <= limit) { chosen = s; break; }
            }
        }
        if (chosen == null) chosen = sizes.get(0);
        size = chosen;
    }

    private static Size findSize(List<Size> sizes, int w, int h) {
        for (Size s : sizes) {
            if (s.getWidth() == w && s.getHeight() == h) return s;
        }
        return null;
    }

    private void openReaderLocked() {
        reader = ImageReader.newInstance(size.getWidth(), size.getHeight(),
                ImageFormat.YUV_420_888, 2);
        reader.setOnImageAvailableListener(this, new Handler(imgThread.getLooper()));
    }

    private void startSessionLocked() throws Exception {
        final CountDownLatch latch = new CountDownLatch(1);
        final String[] failure = new String[1];
        device.createCaptureSession(Collections.singletonList(reader.getSurface()),
                new CameraCaptureSession.StateCallback() {
                    public void onConfigured(CameraCaptureSession s) {
                        session = s;
                        latch.countDown();
                    }
                    public void onConfigureFailed(CameraCaptureSession s) {
                        failure[0] = "No se pudo configurar la cámara";
                        latch.countDown();
                    }
                }, camHandler);
        if (!latch.await(6, TimeUnit.SECONDS)) throw new Exception("La cámara no responde");
        if (session == null) throw new Exception(failure[0] != null ? failure[0] : "No se pudo configurar la cámara");
        applyLocked();
    }

    private Range<Integer> chooseFpsRange(int target) {
        Range<Integer>[] ranges = chars == null ? null
                : chars.get(CameraCharacteristics.CONTROL_AE_AVAILABLE_TARGET_FPS_RANGES);
        if (ranges == null) return null;
        Range<Integer> exact = null;
        Range<Integer> upperExact = null;
        Range<Integer> covering = null;
        for (Range<Integer> r : ranges) {
            if (r.getLower() == target && r.getUpper() == target) exact = r;
            if (r.getUpper() == target) {
                if (upperExact == null || r.getLower() > upperExact.getLower()) upperExact = r;
            }
            if (r.getLower() <= target && target <= r.getUpper()) {
                if (covering == null || r.getUpper() < covering.getUpper()
                        || (r.getUpper() == covering.getUpper() && r.getLower() > covering.getLower())) {
                    covering = r;
                }
            }
        }
        if (exact != null) return exact;
        if (upperExact != null) return upperExact;
        return covering;
    }

    private Range<Integer> anyFpsRange() {
        Range<Integer>[] ranges = chars == null ? null
                : chars.get(CameraCharacteristics.CONTROL_AE_AVAILABLE_TARGET_FPS_RANGES);
        if (ranges == null || ranges.length == 0) return null;
        Range<Integer> best = ranges[0];
        for (Range<Integer> r : ranges) {
            if (r.getUpper() > best.getUpper()) best = r;
        }
        return best;
    }

    private int currentFps() {
        int fps = fpsRange == null ? fpsTarget : fpsRange.getUpper();
        return fps <= 0 ? 30 : fps;
    }

    private void defaultManualExposureLocked() {
        if (chars == null) return;
        Range<Integer> ir = chars.get(CameraCharacteristics.SENSOR_INFO_SENSITIVITY_RANGE);
        if (ir != null) {
            iso = Math.max(ir.getLower(), Math.min(ir.getUpper(), 400));
        }
        Range<Long> er = chars.get(CameraCharacteristics.SENSOR_INFO_EXPOSURE_TIME_RANGE);
        long s = NS_PER_SEC / 30;
        if (er != null) s = Math.max(er.getLower(), Math.min(er.getUpper(), s));
        shutterNs = s;
    }

    private void closeLocked() {
        if (session != null) {
            try { session.stopRepeating(); } catch (Exception ignored) { }
            try { session.close(); } catch (Exception ignored) { }
            session = null;
        }
        if (reader != null) {
            try { reader.close(); } catch (Exception ignored) { }
            reader = null;
        }
        if (device != null) {
            try { device.close(); } catch (Exception ignored) { }
            device = null;
        }
        torch = false;
    }

    private void applyLocked() {
        if (session == null || device == null || reader == null || chars == null) return;
        try {
            CaptureRequest.Builder b = device.createCaptureRequest(CameraDevice.TEMPLATE_PREVIEW);
            b.addTarget(reader.getSurface());
            b.set(CaptureRequest.CONTROL_MODE, CaptureRequest.CONTROL_MODE_AUTO);
            b.set(CaptureRequest.CONTROL_AF_TRIGGER, CaptureRequest.CONTROL_AF_TRIGGER_IDLE);

            Float fmaxObj = chars.get(CameraCharacteristics.LENS_INFO_MINIMUM_FOCUS_DISTANCE);
            float fmax = fmaxObj == null ? 0f : fmaxObj;
            if (afManual && fmax > 0f) {
                b.set(CaptureRequest.CONTROL_AF_MODE, CaptureRequest.CONTROL_AF_MODE_OFF);
                b.set(CaptureRequest.LENS_FOCUS_DISTANCE, clamp(focusDiopters, 0f, fmax));
            } else {
                b.set(CaptureRequest.CONTROL_AF_MODE, CaptureRequest.CONTROL_AF_MODE_CONTINUOUS_PICTURE);
                if (afRegion != null) {
                    b.set(CaptureRequest.CONTROL_AF_REGIONS,
                            new MeteringRectangle[]{new MeteringRectangle(afRegion, MeteringRectangle.METERING_WEIGHT_MAX)});
                }
            }

            if (expManual) {
                Range<Long> er = chars.get(CameraCharacteristics.SENSOR_INFO_EXPOSURE_TIME_RANGE);
                Range<Integer> ir = chars.get(CameraCharacteristics.SENSOR_INFO_SENSITIVITY_RANGE);
                long sh = shutterNs;
                int sens = iso;
                if (er != null) sh = Math.max(er.getLower(), Math.min(er.getUpper(), sh));
                if (ir != null) sens = Math.max(ir.getLower(), Math.min(ir.getUpper(), sens));
                shutterNs = sh;
                iso = sens;
                b.set(CaptureRequest.CONTROL_AE_MODE, CaptureRequest.CONTROL_AE_MODE_OFF);
                b.set(CaptureRequest.SENSOR_EXPOSURE_TIME, sh);
                b.set(CaptureRequest.SENSOR_SENSITIVITY, sens);
                long frame = Math.max(sh + 1000000L, NS_PER_SEC / Math.max(1, currentFps()));
                b.set(CaptureRequest.SENSOR_FRAME_DURATION, frame);
            } else {
                b.set(CaptureRequest.CONTROL_AE_MODE, CaptureRequest.CONTROL_AE_MODE_ON);
                Range<Integer> compensation = chars.get(CameraCharacteristics.CONTROL_AE_COMPENSATION_RANGE);
                Rational step = chars.get(CameraCharacteristics.CONTROL_AE_COMPENSATION_STEP);
                if (compensation != null) {
                    float stepF = step == null ? 1f : (float) step.doubleValue();
                    int steps = Math.round(ev / stepF);
                    steps = Math.max(compensation.getLower(), Math.min(compensation.getUpper(), steps));
                    b.set(CaptureRequest.CONTROL_AE_EXPOSURE_COMPENSATION, steps);
                }
                if (fpsRange != null) b.set(CaptureRequest.CONTROL_AE_TARGET_FPS_RANGE, fpsRange);
            }

            if (torch && hasFlash()) {
                b.set(CaptureRequest.FLASH_MODE, CaptureRequest.FLASH_MODE_TORCH);
            }

            int[] awbs = chars.get(CameraCharacteristics.CONTROL_AWB_AVAILABLE_MODES);
            if (awbs != null) {
                for (int m : awbs) {
                    if (m == awbMode) { b.set(CaptureRequest.CONTROL_AWB_MODE, awbMode); break; }
                }
            }

            Rect active = chars.get(CameraCharacteristics.SENSOR_INFO_ACTIVE_ARRAY_SIZE);
            Float maxZoomObj = chars.get(CameraCharacteristics.SCALER_AVAILABLE_MAX_DIGITAL_ZOOM);
            float maxZoom = maxZoomObj == null ? 1f : maxZoomObj;
            float z = Math.max(1f, Math.min(maxZoom, zoom));
            if (active != null && z > 1.0001f) {
                int cw = Math.round(active.width() / z);
                int ch = Math.round(active.height() / z);
                int cx = active.centerX();
                int cy = active.centerY();
                Rect crop = new Rect(cx - cw / 2, cy - ch / 2, cx + cw / 2, cy + ch / 2);
                crop.intersect(active);
                b.set(CaptureRequest.SCALER_CROP_REGION, crop);
            }

            session.setRepeatingRequest(b.build(), null, camHandler);
            error = null;
        } catch (Exception e) {
            error = message(e);
        }
    }

    // --------------------------------------------------------------- controles

    public JSONObject control(Map<String, String> q) {
        synchronized (lock) {
            try {
                if (q.containsKey("camera")) {
                    String requested = resolveCameraId(q.get("camera"));
                    if (requested != null && !requested.equals(cameraId)) {
                        String previous = cameraId;
                        try {
                            openCameraLocked(requested);
                        } catch (Exception e) {
                            error = message(e);
                            if (previous != null) {
                                try { openCameraLocked(previous); } catch (Exception ignored) { }
                            }
                        }
                    }
                }
                if (q.containsKey("size") && size != null) {
                    String want = q.get("size");
                    String current = size.getWidth() + "x" + size.getHeight();
                    if (want != null && !want.equals(current)) {
                        requestedSize = want;
                        openCameraLocked(cameraId);
                    }
                }
                if (chars != null) {
                    if (q.containsKey("fps")) {
                        int want = (int) parseFloat(q.get("fps"), fpsTarget);
                        if (want == 30 || want == 60) {
                            Range<Integer> wantedRange = chooseFpsRange(want);
                            if (wantedRange != null) {
                                fpsTarget = want;
                                fpsRange = wantedRange;
                                resetRate = true;
                            }
                        }
                    }
                    if (q.containsKey("zoom")) {
                        Float mz = chars.get(CameraCharacteristics.SCALER_AVAILABLE_MAX_DIGITAL_ZOOM);
                        float max = mz == null ? 1f : mz;
                        zoom = clamp(parseFloat(q.get("zoom"), zoom), 1f, max);
                    }
                    if (q.containsKey("torch")) {
                        torch = ("1".equals(q.get("torch")) || "true".equals(q.get("torch"))) && hasFlash();
                    }
                    if (q.containsKey("focus")) {
                        boolean manual = "manual".equals(q.get("focus"));
                        if (manual && !afManual) {
                            Float fm = chars.get(CameraCharacteristics.LENS_INFO_MINIMUM_FOCUS_DISTANCE);
                            float fmax = fm == null ? 0f : fm;
                            focusDiopters = fmax > 0f ? Math.min(1.0f, fmax) : 0f;
                        }
                        afManual = manual;
                        if (manual) afRegion = null;
                    }
                    if (q.containsKey("focus_dist")) {
                        Float fm = chars.get(CameraCharacteristics.LENS_INFO_MINIMUM_FOCUS_DISTANCE);
                        float fmax = fm == null ? 0f : fm;
                        focusDiopters = clamp(parseFloat(q.get("focus_dist"), focusDiopters), 0f, Math.max(0f, fmax));
                    }
                    if (q.containsKey("af")) {
                        applyAfPoint(q.get("af"));
                    }
                    if (q.containsKey("ev")) {
                        Range<Integer> comp = chars.get(CameraCharacteristics.CONTROL_AE_COMPENSATION_RANGE);
                        Rational step = chars.get(CameraCharacteristics.CONTROL_AE_COMPENSATION_STEP);
                        float stepF = step == null ? 1f : (float) step.doubleValue();
                        float lo = comp == null ? ev : comp.getLower() * stepF;
                        float hi = comp == null ? ev : comp.getUpper() * stepF;
                        ev = clamp(parseFloat(q.get("ev"), ev), lo, hi);
                    }
                    if (q.containsKey("exp")) {
                        boolean manual = "manual".equals(q.get("exp"));
                        if (manual && !expManual) {
                            Range<Integer> ir = chars.get(CameraCharacteristics.SENSOR_INFO_SENSITIVITY_RANGE);
                            iso = ir == null ? iso : Math.max(ir.getLower(), Math.min(ir.getUpper(), 400));
                            Range<Long> er = chars.get(CameraCharacteristics.SENSOR_INFO_EXPOSURE_TIME_RANGE);
                            long s = NS_PER_SEC / Math.max(1, currentFps());
                            shutterNs = er == null ? s : Math.max(er.getLower(), Math.min(er.getUpper(), s));
                        }
                        expManual = manual;
                    }
                    if (q.containsKey("iso")) {
                        Range<Integer> ir = chars.get(CameraCharacteristics.SENSOR_INFO_SENSITIVITY_RANGE);
                        int want = (int) parseFloat(q.get("iso"), iso);
                        iso = ir == null ? want : Math.max(ir.getLower(), Math.min(ir.getUpper(), want));
                    }
                    if (q.containsKey("shutter_us")) {
                        Range<Long> er = chars.get(CameraCharacteristics.SENSOR_INFO_EXPOSURE_TIME_RANGE);
                        long want = (long) (parseFloat(q.get("shutter_us"), shutterNs / 1000f) * 1000f);
                        if (want < 1) want = 1;
                        shutterNs = er == null ? want : Math.max(er.getLower(), Math.min(er.getUpper(), want));
                    }
                    if (q.containsKey("wb")) {
                        int m = awbModeFromName(q.get("wb"));
                        int[] available = chars.get(CameraCharacteristics.CONTROL_AWB_AVAILABLE_MODES);
                        if (m >= 0 && available != null) {
                            for (int a : available) {
                                if (a == m) { awbMode = m; break; }
                            }
                        }
                    }
                    if (q.containsKey("auto")) {
                        boolean wanted = "1".equals(q.get("auto")) || "true".equals(q.get("auto"));
                        if (wanted && !qualityAuto) {
                            autoQuality = manualQuality;
                        } else if (!wanted && qualityAuto) {
                            manualQuality = (int) clamp(autoQuality, 20f, 95f);
                        }
                        qualityAuto = wanted;
                    }
                    if (q.containsKey("quality")) {
                        manualQuality = (int) clamp(parseFloat(q.get("quality"), manualQuality), 20f, 95f);
                    }
                    if (q.containsKey("target_kbps")) {
                        targetKbps = (int) clamp(parseFloat(q.get("target_kbps"), targetKbps), 0f, 50000f);
                    }
                    if (q.containsKey("resize")) {
                        allowAutoResize = !"0".equals(q.get("resize"));
                    }
                    if (q.containsKey("auto") || q.containsKey("target_kbps") || q.containsKey("resize")) {
                        lowQualityWindows = 0;
                        autoSizeFloorReached = false;
                    }
                }
                applyLocked();
            } catch (Exception e) {
                error = message(e);
            }
        }
        return caps();
    }

    private void applyAfPoint(String value) {
        if (chars == null || value == null) return;
        String[] parts = value.split(",");
        if (parts.length != 2) return;
        Rect active = chars.get(CameraCharacteristics.SENSOR_INFO_ACTIVE_ARRAY_SIZE);
        if (active == null) return;
        float u = clamp(parseFloat(parts[0], 0.5f), 0f, 1f);
        float v = clamp(parseFloat(parts[1], 0.5f), 0f, 1f);
        int cx = active.left + Math.round(u * active.width());
        int cy = active.top + Math.round(v * active.height());
        int rw = Math.max(active.width() / 5, 16);
        int rh = Math.max(active.height() / 5, 16);
        Rect r = new Rect(cx - rw / 2, cy - rh / 2, cx + rw / 2, cy + rh / 2);
        r.intersect(active);
        afRegion = r;
        afManual = false;
    }

    // ------------------------------------------------------------------- caps

    public JSONObject caps() {
        JSONObject o = new JSONObject();
        try {
            o.put("app", "bobcam");
            o.put("version", 1);
            o.put("port", CamService.PORT);
            o.put("camera", facing == CameraCharacteristics.LENS_FACING_FRONT ? "front" : "back");
            o.put("cameraId", cameraId == null ? JSONObject.NULL : cameraId);
            o.put("cameras", cameraList());
            o.put("error", error == null ? JSONObject.NULL : error);
            if (chars == null) return o;

            Integer so = chars.get(CameraCharacteristics.SENSOR_ORIENTATION);
            o.put("sensorOrientation", so == null ? 0 : so);
            o.put("torchAvailable", hasFlash());
            o.put("torch", torch);
            Float mz = chars.get(CameraCharacteristics.SCALER_AVAILABLE_MAX_DIGITAL_ZOOM);
            o.put("maxZoom", mz == null ? 1.0 : mz.doubleValue());
            o.put("zoom", zoom);
            Float fm = chars.get(CameraCharacteristics.LENS_INFO_MINIMUM_FOCUS_DISTANCE);
            o.put("focusMax", fm == null ? 0.0 : fm.doubleValue());
            o.put("focusAuto", !afManual);
            o.put("focusDist", focusDiopters);

            Range<Integer> comp = chars.get(CameraCharacteristics.CONTROL_AE_COMPENSATION_RANGE);
            Rational step = chars.get(CameraCharacteristics.CONTROL_AE_COMPENSATION_STEP);
            float stepF = step == null ? 1f : (float) step.doubleValue();
            o.put("evStep", stepF);
            o.put("evMin", comp == null ? 0.0 : comp.getLower() * stepF);
            o.put("evMax", comp == null ? 0.0 : comp.getUpper() * stepF);
            o.put("ev", ev);
            o.put("expAuto", !expManual);
            Range<Integer> ir = chars.get(CameraCharacteristics.SENSOR_INFO_SENSITIVITY_RANGE);
            o.put("isoMin", ir == null ? 100 : ir.getLower());
            o.put("isoMax", ir == null ? 3200 : ir.getUpper());
            o.put("iso", iso);
            Range<Long> er = chars.get(CameraCharacteristics.SENSOR_INFO_EXPOSURE_TIME_RANGE);
            o.put("shutterMinUs", er == null ? 30 : er.getLower() / 1000);
            o.put("shutterMaxUs", er == null ? 500000 : er.getUpper() / 1000);
            o.put("shutterUs", shutterNs / 1000);
            o.put("wb", awbName(awbMode));
            JSONArray wbs = new JSONArray();
            Set<Integer> seen = new LinkedHashSet<Integer>();
            int[] modes = chars.get(CameraCharacteristics.CONTROL_AWB_AVAILABLE_MODES);
            if (modes != null) {
                for (int m : modes) {
                    String name = awbName(m);
                    if (name != null && seen.add(m)) wbs.put(name);
                }
            }
            o.put("wbModes", wbs);
            o.put("quality", effectiveQuality());
            o.put("qualityAuto", qualityAuto);
            o.put("targetKbps", targetKbps);
            o.put("manualQuality", manualQuality);
            JSONArray sizes = new JSONArray();
            for (Size s : outputSizes()) sizes.put(s.getWidth() + "x" + s.getHeight());
            o.put("sizes", sizes);
            o.put("size", size == null ? JSONObject.NULL : size.getWidth() + "x" + size.getHeight());
            o.put("fpsOptions", fpsOptions());
            o.put("fps", currentFps());
            String note = fpsNote();
            o.put("fpsNote", note == null ? JSONObject.NULL : note);
        } catch (Exception e) {
            try { o.put("error", message(e)); } catch (Exception ignored) { }
        }
        return o;
    }

    private JSONArray fpsOptions() {
        JSONArray out = new JSONArray();
        boolean has30 = false;
        boolean has60 = false;
        Range<Integer>[] ranges = chars == null ? null
                : chars.get(CameraCharacteristics.CONTROL_AE_AVAILABLE_TARGET_FPS_RANGES);
        if (ranges != null) {
            for (Range<Integer> r : ranges) {
                if (r.getLower() <= 30 && 30 <= r.getUpper()) has30 = true;
                if (r.getLower() <= 60 && 60 <= r.getUpper()) has60 = true;
            }
        }
        if (has30) out.put(30);
        if (has60) out.put(60);
        if (out.length() == 0) out.put(currentFps());
        return out;
    }

    private JSONArray cameraList() {
        JSONArray out = new JSONArray();
        try {
            for (String id : manager.getCameraIdList()) {
                CameraCharacteristics c = manager.getCameraCharacteristics(id);
                JSONObject o = new JSONObject();
                o.put("id", id);
                Integer f = c.get(CameraCharacteristics.LENS_FACING);
                int facingValue = f == null ? -1 : f;
                o.put("facing", facingValue);
                String label = "Cámara " + id + " · "
                        + (facingValue == CameraCharacteristics.LENS_FACING_FRONT ? "frontal" : "trasera");
                float[] focal = c.get(CameraCharacteristics.LENS_INFO_AVAILABLE_FOCAL_LENGTHS);
                if (focal != null && focal.length > 0) {
                    label += String.format(Locale.US, " · %.1f mm", focal[0]);
                }
                int maxFps = 30;
                Range<Integer>[] ranges = c.get(CameraCharacteristics.CONTROL_AE_AVAILABLE_TARGET_FPS_RANGES);
                if (ranges != null) {
                    for (Range<Integer> r : ranges) {
                        if (r.getUpper() >= 60) { maxFps = 60; break; }
                    }
                }
                label += " · " + maxFps + " fps";
                o.put("label", label);
                o.put("maxFps", maxFps);
                out.put(o);
            }
        } catch (Exception e) {
            try {
                JSONObject errorObject = new JSONObject();
                errorObject.put("error", message(e));
                out.put(errorObject);
            } catch (Exception ignored) { }
        }
        return out;
    }

    private String fpsNote() {
        Range<Integer>[] normal = chars == null ? null
                : chars.get(CameraCharacteristics.CONTROL_AE_AVAILABLE_TARGET_FPS_RANGES);
        if (normal != null) {
            for (Range<Integer> r : normal) {
                if (r.getUpper() >= 60) return null;
            }
        }
        StreamConfigurationMap map = chars == null ? null
                : chars.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP);
        if (map != null) {
            Size[] sizes = map.getHighSpeedVideoSizes();
            if (sizes != null) {
                for (Size s : sizes) {
                    Range<Integer>[] ranges = map.getHighSpeedVideoFpsRangesFor(s);
                    if (ranges == null) continue;
                    for (Range<Integer> r : ranges) {
                        if (r.getUpper() >= 60) {
                            return "60 fps no disponible para apps externas en este móvil; máximo "
                                    + currentFps() + " fps";
                        }
                    }
                }
            }
        }
        return null;
    }

    private int effectiveQuality() {
        return qualityAuto ? autoQuality : manualQuality;
    }

    /** Diagnóstico de todas las cámaras y sus rangos FPS / alta velocidad. */
    public JSONObject cameras() {
        JSONObject root = new JSONObject();
        try {
            JSONArray array = new JSONArray();
            for (String id : manager.getCameraIdList()) {
                CameraCharacteristics c = manager.getCameraCharacteristics(id);
                JSONObject o = new JSONObject();
                o.put("id", id);
                Integer facingValue = c.get(CameraCharacteristics.LENS_FACING);
                o.put("facing", facingValue == null ? -1 : facingValue);
                Integer level = c.get(CameraCharacteristics.INFO_SUPPORTED_HARDWARE_LEVEL);
                o.put("level", level == null ? -1 : level);
                JSONArray rangesOut = new JSONArray();
                Range<Integer>[] ranges = c.get(CameraCharacteristics.CONTROL_AE_AVAILABLE_TARGET_FPS_RANGES);
                if (ranges != null) {
                    for (Range<Integer> r : ranges) rangesOut.put(r.getLower() + "-" + r.getUpper());
                }
                o.put("fpsRanges", rangesOut);
                StreamConfigurationMap map = c.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP);
                if (map != null) {
                    JSONArray highSpeed = new JSONArray();
                    Size[] sizes = map.getHighSpeedVideoSizes();
                    if (sizes != null) {
                        for (Size s : sizes) {
                            JSONObject entry = new JSONObject();
                            entry.put("size", s.getWidth() + "x" + s.getHeight());
                            JSONArray fpsOut = new JSONArray();
                            Range<Integer>[] fpsRanges = map.getHighSpeedVideoFpsRangesFor(s);
                            if (fpsRanges != null) {
                                for (Range<Integer> r : fpsRanges) fpsOut.put(r.getLower() + "-" + r.getUpper());
                            }
                            entry.put("fps", fpsOut);
                            highSpeed.put(entry);
                        }
                    }
                    o.put("highSpeed", highSpeed);
                }
                array.put(o);
            }
            root.put("cameras", array);
        } catch (Exception e) {
            try { root.put("error", message(e)); } catch (Exception ignored) { }
        }
        return root;
    }

    private void updateRate(int bytes) {
        if (resetRate) {
            resetRate = false;
            rateStartNs = 0;
            rateFrames = 0;
            rateBytes = 0;
            smoothFps = 0;
            smoothKbps = 0;
        }
        long now = System.nanoTime();
        if (rateStartNs == 0) rateStartNs = now;
        rateFrames++;
        rateBytes += bytes;
        long elapsed = now - rateStartNs;
        if (elapsed < 1000000000L) return;

        double seconds = elapsed / 1000000000.0;
        double fps = rateFrames / seconds;
        double kbps = rateBytes * 8.0 / seconds / 1000.0;
        rateStartNs = now;
        rateFrames = 0;
        rateBytes = 0;
        if (smoothFps == 0.0) {
            smoothFps = fps;
            smoothKbps = kbps;
        } else {
            smoothFps = smoothFps * 0.5 + fps * 0.5;
            smoothKbps = smoothKbps * 0.5 + kbps * 0.5;
        }

        if (!qualityAuto || targetKbps <= 0) {
            lowQualityWindows = 0;
            return;
        }
        int targetFps = currentFps();
        int q = autoQuality;
        int step = 0;
        boolean exposureLimited = expManual
                && shutterNs >= (long) (NS_PER_SEC * 0.9 / Math.max(1, targetFps));
        if (!exposureLimited && smoothFps < targetFps * 0.9) {
            step = -8;
        } else if (smoothKbps > targetKbps * 2.0) {
            step = -12;
        } else if (smoothKbps > targetKbps * 1.15) {
            step = -5;
        } else if (smoothKbps < targetKbps * 0.65 && smoothFps >= targetFps * 0.95 && q < 85) {
            step = 2;
        }
        if (step != 0) {
            autoQuality = Math.max(20, Math.min(85, q + step));
        }

        if (!allowAutoResize) {
            lowQualityWindows = 0;
            return;
        }
        if (autoQuality <= 20 && smoothKbps > targetKbps * 1.25
                && smoothFps >= targetFps * 0.9) {
            lowQualityWindows++;
        } else {
            lowQualityWindows = 0;
        }
        if (lowQualityWindows >= 2 && !resizePending && !autoSizeFloorReached) {
            lowQualityWindows = 0;
            resizePending = true;
            Thread resizer = new Thread(new Runnable() {
                public void run() {
                    synchronized (lock) {
                        try {
                            lowerResolutionLocked();
                        } catch (Exception e) {
                            error = message(e);
                            autoSizeFloorReached = true;
                        } finally {
                            resizePending = false;
                        }
                    }
                }
            }, "camlink-auto-size");
            resizer.setDaemon(true);
            resizer.start();
        }
    }

    private void lowerResolutionLocked() throws Exception {
        if (size == null) {
            autoSizeFloorReached = true;
            return;
        }
        List<Size> sizes = outputSizes();
        long currentArea = (long) size.getWidth() * size.getHeight();
        long maxArea = (long) (currentArea * 0.55);
        Size next = null;
        for (Size candidate : sizes) {
            if ((long) candidate.getWidth() * candidate.getHeight() <= maxArea) {
                next = candidate;
                break;
            }
        }
        if (next == null
                || (long) next.getWidth() * next.getHeight() >= currentArea) {
            autoSizeFloorReached = true;
            return;
        }
        requestedSize = next.getWidth() + "x" + next.getHeight();
        openCameraLocked(cameraId);
    }

    // ---------------------------------------------------------------- imagen

    public void onImageAvailable(ImageReader r) {
        Image image = r.acquireLatestImage();
        if (image == null) return;
        try {
            int w = image.getWidth();
            int h = image.getHeight();
            byte[] nv21 = toNv21(image);
            ByteArrayOutputStream out = new ByteArrayOutputStream(w * h / 3);
            YuvImage yuv = new YuvImage(nv21, ImageFormat.NV21, w, h, null);
            yuv.compressToJpeg(new Rect(0, 0, w, h), effectiveQuality(), out);
            byte[] jpeg = out.toByteArray();
            frames.publish(jpeg);
            updateRate(jpeg.length);
        } catch (Throwable t) {
            error = "Error de vídeo: " + message(t);
        } finally {
            try { image.close(); } catch (Exception ignored) { }
        }
    }

    private static byte[] toNv21(Image image) {
        int w = image.getWidth();
        int h = image.getHeight();
        Image.Plane[] planes = image.getPlanes();
        byte[] out = new byte[w * h * 3 / 2];

        ByteBuffer yBuf = planes[0].getBuffer();
        int yRowStride = planes[0].getRowStride();
        int yPixStride = planes[0].getPixelStride();
        int pos = 0;
        for (int row = 0; row < h; row++) {
            if (yPixStride == 1) {
                yBuf.position(row * yRowStride);
                yBuf.get(out, pos, w);
            } else {
                for (int col = 0; col < w; col++) {
                    out[pos + col] = yBuf.get(row * yRowStride + col * yPixStride);
                }
            }
            pos += w;
        }

        ByteBuffer uBuf = planes[1].getBuffer();
        ByteBuffer vBuf = planes[2].getBuffer();
        int uRowStride = planes[1].getRowStride();
        int uPixStride = planes[1].getPixelStride();
        int vRowStride = planes[2].getRowStride();
        int vPixStride = planes[2].getPixelStride();
        for (int row = 0; row < h / 2; row++) {
            for (int col = 0; col < w / 2; col++) {
                out[pos++] = vBuf.get(row * vRowStride + col * vPixStride);
                out[pos++] = uBuf.get(row * uRowStride + col * uPixStride);
            }
        }
        return out;
    }

    // --------------------------------------------------------------- util

    private boolean hasFlash() {
        if (chars == null) return false;
        Boolean f = chars.get(CameraCharacteristics.FLASH_INFO_AVAILABLE);
        return f != null && f;
    }

    private static String awbName(int mode) {
        switch (mode) {
            case CaptureRequest.CONTROL_AWB_MODE_AUTO: return "auto";
            case CaptureRequest.CONTROL_AWB_MODE_INCANDESCENT: return "incandescent";
            case CaptureRequest.CONTROL_AWB_MODE_FLUORESCENT: return "fluorescent";
            case CaptureRequest.CONTROL_AWB_MODE_WARM_FLUORESCENT: return "warm_fluorescent";
            case CaptureRequest.CONTROL_AWB_MODE_DAYLIGHT: return "daylight";
            case CaptureRequest.CONTROL_AWB_MODE_CLOUDY_DAYLIGHT: return "cloudy";
            case CaptureRequest.CONTROL_AWB_MODE_TWILIGHT: return "twilight";
            case CaptureRequest.CONTROL_AWB_MODE_SHADE: return "shade";
            default: return null;
        }
    }

    private static int awbModeFromName(String name) {
        if (name == null) return -1;
        if ("auto".equals(name)) return CaptureRequest.CONTROL_AWB_MODE_AUTO;
        if ("incandescent".equals(name)) return CaptureRequest.CONTROL_AWB_MODE_INCANDESCENT;
        if ("fluorescent".equals(name)) return CaptureRequest.CONTROL_AWB_MODE_FLUORESCENT;
        if ("warm_fluorescent".equals(name)) return CaptureRequest.CONTROL_AWB_MODE_WARM_FLUORESCENT;
        if ("daylight".equals(name)) return CaptureRequest.CONTROL_AWB_MODE_DAYLIGHT;
        if ("cloudy".equals(name)) return CaptureRequest.CONTROL_AWB_MODE_CLOUDY_DAYLIGHT;
        if ("twilight".equals(name)) return CaptureRequest.CONTROL_AWB_MODE_TWILIGHT;
        if ("shade".equals(name)) return CaptureRequest.CONTROL_AWB_MODE_SHADE;
        return -1;
    }

    private static float parseFloat(String s, float fallback) {
        if (s == null) return fallback;
        try { return Float.parseFloat(s); } catch (Exception e) { return fallback; }
    }

    private static float clamp(float v, float lo, float hi) {
        if (v < lo) return lo;
        if (v > hi) return hi;
        return v;
    }

    private static String message(Throwable t) {
        String m = t.getMessage();
        return (m == null || m.length() == 0) ? t.getClass().getSimpleName() : m;
    }
}
