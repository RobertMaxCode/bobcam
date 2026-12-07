package com.rober.camlink;

import java.io.OutputStream;
import java.net.Socket;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.CopyOnWriteArrayList;

/** Reparte cada JPEG entre todos los clientes MJPEG con una cola corta (el lento pierde frames, no frena la cámara). */
public class Frames {
    public static final int MaxClients = 4;

    public static class Client {
        private final Socket socket;
        private final OutputStream out;
        private final ArrayBlockingQueue<byte[]> queue = new ArrayBlockingQueue<byte[]>(3);
        private final Frames owner;
        private volatile boolean closed;
        private final Thread writer;

        Client(final Frames owner, Socket socket, OutputStream out) {
            this.owner = owner;
            this.socket = socket;
            this.out = out;
            this.writer = new Thread(new Runnable() {
                public void run() {
                    try {
                        out.write(("HTTP/1.1 200 OK\r\n"
                                + "Content-Type: multipart/x-mixed-replace; boundary=frame\r\n"
                                + "Cache-Control: no-store\r\n"
                                + "Pragma: no-cache\r\n"
                                + "Connection: close\r\n\r\n").getBytes("UTF-8"));
                        out.flush();
                        while (!closed) {
                            byte[] f = queue.take();
                            String h = "--frame\r\nContent-Type: image/jpeg\r\nContent-Length: "
                                    + f.length + "\r\n\r\n";
                            out.write(h.getBytes("UTF-8"));
                            out.write(f);
                            out.write("\r\n".getBytes("UTF-8"));
                            out.flush();
                        }
                    } catch (Exception ignored) {
                        // cliente desconectado
                    } finally {
                        try { socket.close(); } catch (Exception ignored) { }
                        owner.remove(Client.this);
                    }
                }
            }, "camlink-client");
            this.writer.setDaemon(true);
        }

        public void start() { writer.start(); }

        public void offer(byte[] frame) {
            if (closed) return;
            if (!queue.offer(frame)) {
                queue.poll();
                queue.offer(frame);
            }
        }

        public void close() {
            closed = true;
            writer.interrupt();
            try { socket.close(); } catch (Exception ignored) { }
        }
    }

    private final CopyOnWriteArrayList<Client> clients = new CopyOnWriteArrayList<Client>();
    private volatile byte[] latest;

    public byte[] latest() { return latest; }

    public void publish(byte[] jpeg) {
        latest = jpeg;
        for (Client c : clients) c.offer(jpeg);
    }

    // shortcut: un cliente que no lee retiene su hilo; el tope acota el daño, no lo elimina.
    public synchronized Client add(Socket socket, OutputStream out) {
        if (clients.size() >= MaxClients) return null;
        Client c = new Client(this, socket, out);
        clients.add(c);
        c.start();
        return c;
    }

    public void remove(Client c) { clients.remove(c); }

    public void closeAll() {
        for (Client c : clients) c.close();
        clients.clear();
    }
}
