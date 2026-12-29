package com.watchlist.tv;

import android.content.ComponentName;
import android.content.Context;
import android.media.MediaMetadata;
import android.media.session.MediaController;
import android.media.session.MediaSessionManager;
import android.media.session.PlaybackState;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.provider.Settings;
import android.service.notification.NotificationListenerService;
import android.service.notification.StatusBarNotification;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;

/**
 * Notices what was watched in streaming apps. Android shows playback of other apps only to a
 * notification listener. The manifest turns every notification type off, and nothing here reads one.
 */
public final class VodListener extends NotificationListenerService {
    private static final Set<String> APPS = Set.of(
            "com.wbd.stream",
            "com.amazon.amazonvideo.livingroom",
            "com.amazon.avod.thirdpartyclient",
            "com.skyshowtime.skyshowtime.google",
            "com.disney.disneyplus",
            "com.crunchyroll.crunchyroid");
    private static final long SAMPLE_MS = 15 * 1000;

    private final Handler handler = new Handler(Looper.getMainLooper());
    private final Map<MediaController, MediaController.Callback> controllers = new HashMap<>();
    private final Map<String, VodSession> sessions = new HashMap<>();
    private final Runnable sample = this::sample;
    private final MediaSessionManager.OnActiveSessionsChangedListener sessionsChanged = this::follow;
    private VodOutbox outbox;
    private boolean connected;

    static boolean isAllowed(Context context) {
        String listeners = Settings.Secure.getString(context.getContentResolver(), "enabled_notification_listeners");
        ComponentName component = new ComponentName(context, VodListener.class);
        for (String listener : listeners == null ? new String[0] : listeners.split(":")) {
            if (component.equals(ComponentName.unflattenFromString(listener))) {
                return true;
            }
        }
        return false;
    }

    @Override
    public void onListenerConnected() {
        if (connected) {
            return;
        }
        connected = true;
        outbox = new VodOutbox(this);
        outbox.send();
        ComponentName component = new ComponentName(this, VodListener.class);
        MediaSessionManager manager = (MediaSessionManager) getSystemService(MEDIA_SESSION_SERVICE);
        manager.addOnActiveSessionsChangedListener(sessionsChanged, component, handler);
        follow(manager.getActiveSessions(component));
    }

    @Override
    public void onListenerDisconnected() {
        disconnect();
    }

    @Override
    public void onDestroy() {
        disconnect();
        super.onDestroy();
    }

    @Override
    public void onNotificationPosted(StatusBarNotification notification) {
        // Notifications are not used.
    }

    private void disconnect() {
        if (!connected) {
            return;
        }
        connected = false;
        ((MediaSessionManager) getSystemService(MEDIA_SESSION_SERVICE))
                .removeOnActiveSessionsChangedListener(sessionsChanged);
        follow(List.of());
        handler.removeCallbacks(sample);
        outbox.close();
    }

    private void follow(List<MediaController> active) {
        for (Map.Entry<MediaController, MediaController.Callback> entry : controllers.entrySet()) {
            entry.getKey().unregisterCallback(entry.getValue());
        }
        controllers.clear();
        for (MediaController controller : active == null ? List.<MediaController>of() : active) {
            if (APPS.contains(controller.getPackageName())) {
                MediaController.Callback callback = new MediaController.Callback() {
                    @Override
                    public void onPlaybackStateChanged(PlaybackState state) {
                        sample();
                    }

                    @Override
                    public void onMetadataChanged(MediaMetadata metadata) {
                        sample();
                    }
                };
                controller.registerCallback(callback, handler);
                controllers.put(controller, callback);
            }
        }
        sample();
    }

    private void sample() {
        handler.removeCallbacks(sample);
        long now = SystemClock.elapsedRealtime();
        boolean playing = false;
        List<String> present = new ArrayList<>();
        for (MediaController controller : controllers.keySet()) {
            String app = controller.getPackageName();
            PlaybackState state = controller.getPlaybackState();
            MediaMetadata metadata = controller.getMetadata();
            if (state == null || metadata == null
                    || state.getState() == PlaybackState.STATE_NONE
                    || state.getState() == PlaybackState.STATE_STOPPED) {
                continue;
            }
            VodSession.Fields fields = read(metadata);
            if (fields.isEmpty()) {
                continue;
            }
            present.add(app);
            VodSession session = sessions.get(app);
            if (session == null || !session.fields.equals(fields)) {
                end(app);
                session = new VodSession(fields);
                sessions.put(app, session);
            }
            boolean plays = state.getState() == PlaybackState.STATE_PLAYING;
            playing |= plays;
            long position = state.getPosition();
            if (plays && state.getLastPositionUpdateTime() > 0) {
                position += (long) ((now - state.getLastPositionUpdateTime()) * state.getPlaybackSpeed());
            }
            if (session.update(plays, position, metadata.getLong(MediaMetadata.METADATA_KEY_DURATION), now)) {
                outbox.add(app, session);
            }
        }
        for (String app : new ArrayList<>(sessions.keySet())) {
            if (!present.contains(app)) {
                end(app);
            }
        }
        if (playing && connected) {
            handler.postDelayed(sample, SAMPLE_MS);
        }
    }

    private void end(String app) {
        VodSession session = sessions.remove(app);
        if (session != null && session.end()) {
            outbox.add(app, session);
        }
    }

    private static VodSession.Fields read(MediaMetadata metadata) {
        return new VodSession.Fields(
                metadata.getString(MediaMetadata.METADATA_KEY_TITLE),
                metadata.getString(MediaMetadata.METADATA_KEY_DISPLAY_TITLE),
                metadata.getString(MediaMetadata.METADATA_KEY_DISPLAY_SUBTITLE),
                metadata.getString(MediaMetadata.METADATA_KEY_MEDIA_ID),
                metadata.getString(MediaMetadata.METADATA_KEY_DATE));
    }
}
