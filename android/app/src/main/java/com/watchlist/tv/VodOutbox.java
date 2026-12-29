package com.watchlist.tv;

import android.content.Context;
import android.content.SharedPreferences;
import java.time.Instant;
import java.util.UUID;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.TimeUnit;
import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

/** Watched titles that wait for the backend, also after a restart. */
final class VodOutbox {
    private static final String KEY = "plays";
    private static final int LIMIT = 200;
    private static final long RETRY_MINUTES = 10;

    private final SharedPreferences preferences;
    private final WatchlistApiClient apiClient = new WatchlistApiClient(WatchlistConfig.apiBaseUrl());
    private final ScheduledExecutorService executor = Executors.newSingleThreadScheduledExecutor();

    VodOutbox(Context context) {
        preferences = context.getSharedPreferences("vod_outbox", Context.MODE_PRIVATE);
    }

    void add(String app, VodSession session) {
        try {
            JSONObject play = toJson(app, session, UUID.randomUUID().toString(), Instant.now().toString());
            synchronized (this) {
                JSONArray plays = read();
                plays.put(play);
                while (plays.length() > LIMIT) {
                    plays.remove(0);
                }
                write(plays);
            }
            send();
        } catch (JSONException exception) {
            throw new IllegalStateException(exception);
        }
    }

    static JSONObject toJson(String app, VodSession session, String id, String watchedAt) throws JSONException {
        return new JSONObject()
                .put("id", id)
                .put("app", app)
                .put("title", session.fields.title)
                .put("displayTitle", session.fields.displayTitle)
                .put("displaySubtitle", session.fields.displaySubtitle)
                .put("mediaId", session.fields.mediaId)
                .put("date", session.fields.date)
                .put("durationSeconds", session.durationMs > 0 ? session.durationMs / 1000 : null)
                .put("positionSeconds", session.positionMs / 1000)
                .put("playedSeconds", session.playedMs / 1000)
                .put("watchedAt", watchedAt);
    }

    /** Sends everything in the background. What fails is tried again later. */
    void send() {
        if (!executor.isShutdown()) {
            executor.execute(this::sendAll);
        }
    }

    void close() {
        // A play that is being sent stays stored until the backend confirms it.
        executor.shutdown();
    }

    private void sendAll() {
        try {
            while (true) {
                JSONObject play;
                synchronized (this) {
                    play = read().optJSONObject(0);
                }
                if (play == null) {
                    return;
                }
                apiClient.sendVodPlay(play);
                synchronized (this) {
                    JSONArray plays = read();
                    if (plays.length() > 0 && plays.getJSONObject(0).getString("id").equals(play.getString("id"))) {
                        plays.remove(0);
                        write(plays);
                    }
                }
            }
        } catch (Exception exception) {
            if (!executor.isShutdown()) {
                executor.schedule(this::sendAll, RETRY_MINUTES, TimeUnit.MINUTES);
            }
        }
    }

    private JSONArray read() {
        try {
            return new JSONArray(preferences.getString(KEY, "[]"));
        } catch (JSONException exception) {
            return new JSONArray();
        }
    }

    private void write(JSONArray plays) {
        preferences.edit().putString(KEY, plays.toString()).commit();
    }
}
