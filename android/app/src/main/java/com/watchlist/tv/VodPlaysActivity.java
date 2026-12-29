package com.watchlist.tv;

import android.app.Activity;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.view.View;
import android.view.ViewGroup;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import java.time.Instant;
import java.time.OffsetDateTime;
import java.time.ZoneId;
import java.time.format.DateTimeFormatter;
import java.util.List;
import java.util.Locale;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/** Titles noticed in streaming apps. A trial: nothing here is saved to Trakt. */
public final class VodPlaysActivity extends Activity {
    private static final int MATCH = ViewGroup.LayoutParams.MATCH_PARENT;
    private static final int WRAP = ViewGroup.LayoutParams.WRAP_CONTENT;

    private final ExecutorService executor = Executors.newSingleThreadExecutor();
    private final Handler mainHandler = new Handler(Looper.getMainLooper());
    private LinearLayout rows;
    private TextView message;
    private boolean destroyed;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        boolean television = ExternalAppLauncher.isTelevision(this);
        int edge = Ui.dp(this, television ? 40 : 16);
        LinearLayout column = new LinearLayout(this);
        column.setOrientation(LinearLayout.VERTICAL);
        column.setPadding(edge, Ui.dp(this, 32), edge, Ui.dp(this, 32));

        TextView title = Ui.text(this, 26, Ui.TEXT, true);
        title.setText(R.string.vod_title);
        column.addView(title);
        TextView help = Ui.text(this, 15, Ui.TEXT_MUTED, false);
        help.setText(R.string.vod_help);
        help.setPadding(0, Ui.dp(this, 4), 0, Ui.dp(this, 16));
        column.addView(help);
        if (!VodListener.isAllowed(this)) {
            TextView off = Ui.text(this, 15, Ui.ERROR, true);
            off.setText(R.string.vod_not_allowed);
            off.setPadding(0, 0, 0, Ui.dp(this, 16));
            column.addView(off);
        }
        message = Ui.text(this, 16, Ui.TEXT_MUTED, false);
        message.setText(R.string.message_loading);
        column.addView(message);
        rows = new LinearLayout(this);
        rows.setOrientation(LinearLayout.VERTICAL);
        column.addView(rows);

        ScrollView scroll = new ScrollView(this);
        scroll.setBackgroundColor(Ui.BACKGROUND);
        scroll.setFitsSystemWindows(true);
        scroll.setFocusable(false);
        scroll.addView(column);
        setContentView(scroll);
        load();
    }

    @Override
    protected void onDestroy() {
        destroyed = true;
        executor.shutdownNow();
        super.onDestroy();
    }

    private void load() {
        executor.execute(() -> {
            try {
                List<VodPlay> plays = new WatchlistApiClient(WatchlistConfig.apiBaseUrl()).getVodPlays();
                onMain(() -> show(plays));
            } catch (Exception exception) {
                onMain(() -> message.setText(R.string.message_backend_error));
            }
        });
    }

    private void onMain(Runnable work) {
        mainHandler.post(() -> {
            if (!destroyed) {
                work.run();
            }
        });
    }

    private void show(List<VodPlay> plays) {
        message.setText(plays.isEmpty() ? getString(R.string.vod_empty) : "");
        message.setVisibility(plays.isEmpty() ? View.VISIBLE : View.GONE);
        DateTimeFormatter format = DateTimeFormatter.ofPattern("d MMM, HH:mm", Locale.getDefault())
                .withZone(ZoneId.systemDefault());
        for (VodPlay play : plays) {
            rows.addView(createRow(play, format));
        }
        if (rows.getChildCount() > 0) {
            rows.getChildAt(0).requestFocus();
        }
    }

    private View createRow(VodPlay play, DateTimeFormatter format) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.VERTICAL);
        int padding = Ui.dp(this, 14);
        row.setPadding(padding, padding, padding, padding);
        // The remote scrolls the list by moving over the rows.
        row.setFocusable(true);
        Ui.hideSystemFocusHighlight(row);
        row.setBackground(Ui.rounded(this, Ui.SURFACE, 12));
        row.setOnFocusChangeListener((view, focused) ->
                view.setBackground(Ui.rounded(this, focused ? Ui.SURFACE_HIGH : Ui.SURFACE, 12)));

        boolean single = play.matches.size() == 1;
        TextView title = Ui.text(this, 18, Ui.TEXT, true);
        title.setText(single ? play.matches.get(0) : play.reported.isEmpty() ? "?" : play.reported);
        row.addView(title);
        TextView facts = Ui.text(this, 14, Ui.TEXT_MUTED, false);
        Instant watchedAt = OffsetDateTime.parse(play.watchedAt).toInstant();
        facts.setText(play.serviceName() + " \u00b7 " + format.format(watchedAt));
        facts.setPadding(0, Ui.dp(this, 2), 0, 0);
        row.addView(facts);
        TextView status = Ui.text(this, 14, VodPlay.CERTAIN.equals(play.status) ? Ui.ACCENT : Ui.TEXT_MUTED, true);
        status.setText(statusText(play));
        status.setPadding(0, Ui.dp(this, 4), 0, 0);
        row.addView(status);

        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(MATCH, WRAP);
        params.bottomMargin = Ui.dp(this, 10);
        row.setLayoutParams(params);
        return row;
    }

    private String statusText(VodPlay play) {
        switch (play.status) {
            case VodPlay.CERTAIN:
                return getString(R.string.vod_certain);
            case VodPlay.UNCERTAIN:
                return play.matches.size() > 1
                        ? getString(R.string.vod_uncertain_choice, String.join(", ", play.matches))
                        : getString(R.string.vod_uncertain);
            case VodPlay.UNFINISHED:
                return getString(R.string.vod_unfinished);
            default:
                return getString(R.string.vod_unknown);
        }
    }
}
