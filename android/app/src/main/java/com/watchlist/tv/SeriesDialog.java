package com.watchlist.tv;

import android.app.Activity;
import android.app.Dialog;
import android.os.Handler;
import android.os.Looper;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.HorizontalScrollView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import java.util.HashSet;
import java.util.Set;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/** Full-screen seasons and episodes of a series, with a download button for each season. */
final class SeriesDialog extends Dialog {
    private static final int MATCH = ViewGroup.LayoutParams.MATCH_PARENT;
    private static final int WRAP = ViewGroup.LayoutParams.WRAP_CONTENT;

    private final ExecutorService executor = Executors.newSingleThreadExecutor();
    private final Handler mainHandler = new Handler(Looper.getMainLooper());
    private final WatchlistApiClient apiClient;
    private final SeriesInfo series;
    private final int edge;
    private final LinearLayout chips;
    private final LinearLayout episodes;
    private final ScrollView episodeScroll;
    private final TextView progress;
    private final TextView message;
    private final TextView download;
    private final Set<Integer> requested = new HashSet<>();
    private SeriesInfo.Season season;
    private SeasonDownloads downloads;
    private boolean requesting;
    private boolean closed;

    SeriesDialog(Activity activity, boolean television, String title, SeriesInfo series, WatchlistApiClient apiClient) {
        super(activity, android.R.style.Theme_Black_NoTitleBar);
        this.series = series;
        this.apiClient = apiClient;
        edge = dp(television ? 48 : 16);

        LinearLayout root = column();
        root.setBackgroundColor(Ui.BACKGROUND);
        root.setFitsSystemWindows(true);
        TextView heading = Ui.singleLine(Ui.text(activity, 26, Ui.TEXT, true));
        heading.setText(title);
        heading.setPadding(edge, dp(television ? 24 : 16), edge, dp(10));
        root.addView(heading);

        chips = new LinearLayout(activity);
        chips.setPadding(edge, 0, edge, 0);
        HorizontalScrollView chipScroll = new HorizontalScrollView(activity);
        chipScroll.setHorizontalScrollBarEnabled(false);
        chipScroll.setFocusable(false);
        chipScroll.addView(chips);
        root.addView(chipScroll);

        LinearLayout bar = new LinearLayout(activity);
        bar.setGravity(Gravity.CENTER_VERTICAL);
        bar.setPadding(edge, dp(12), edge, dp(6));
        progress = Ui.text(activity, 15, Ui.TEXT_MUTED, true);
        bar.addView(progress, new LinearLayout.LayoutParams(0, WRAP, 1));
        download = Ui.button(activity, "", Ui.ACCENT, Ui.BACKGROUND);
        download.setVisibility(View.GONE);
        download.setOnClickListener(view -> request());
        bar.addView(download, new LinearLayout.LayoutParams(WRAP, dp(46)));
        root.addView(bar);
        message = Ui.text(activity, 15, Ui.TEXT_MUTED, false);
        message.setPadding(edge, 0, edge, dp(8));
        root.addView(message);

        episodes = column();
        episodes.setPadding(edge, 0, edge, dp(24));
        episodeScroll = new ScrollView(activity);
        episodeScroll.setVerticalScrollBarEnabled(false);
        episodeScroll.setFocusable(false);
        episodeScroll.addView(episodes);
        root.addView(episodeScroll, new LinearLayout.LayoutParams(MATCH, 0, 1));
        setContentView(root, new ViewGroup.LayoutParams(MATCH, MATCH));

        SeriesInfo.Season current = series.currentSeason();
        for (SeriesInfo.Season option : series.seasons) {
            TextView chip = addChip(option);
            if (option == current) {
                chip.requestFocus();
                chipScroll.post(() -> chipScroll.scrollTo(Math.max(0, chip.getLeft() - edge), 0));
            }
        }
        select(current);
        loadDownloads();
    }

    @Override
    protected void onStop() {
        closed = true;
        executor.shutdown();
        super.onStop();
    }

    private TextView addChip(SeriesInfo.Season option) {
        TextView chip = Ui.button(
                getContext(), getContext().getString(R.string.series_season, option.number), Ui.SURFACE_HIGH, Ui.TEXT);
        chip.setTag(option);
        chip.setTextSize(15);
        chip.setPadding(dp(16), 0, dp(16), 0);
        chip.setOnClickListener(view -> select(option));
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(WRAP, dp(42));
        params.setMarginEnd(dp(8));
        chips.addView(chip, params);
        return chip;
    }

    private void select(SeriesInfo.Season selected) {
        season = selected;
        for (int index = 0; index < chips.getChildCount(); index++) {
            TextView chip = (TextView) chips.getChildAt(index);
            boolean on = chip.getTag() == selected;
            Ui.styleButton(chip, on ? Ui.ACCENT : Ui.SURFACE_HIGH, on ? Ui.BACKGROUND : Ui.TEXT);
        }
        episodes.removeAllViews();
        for (SeriesInfo.Episode episode : selected.episodes) {
            episodes.addView(episodeRow(episode));
        }
        episodeScroll.scrollTo(0, 0);
        message.setText("");
        showDownload();
    }

    private View episodeRow(SeriesInfo.Episode episode) {
        boolean next = series.next != null
                && series.next.season == episode.season
                && series.next.number == episode.number;
        LinearLayout row = new LinearLayout(getContext());
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(dp(12), dp(11), dp(12), dp(11));
        // Focusable, so the remote can scroll the list.
        row.setFocusable(true);
        Ui.hideSystemFocusHighlight(row);
        row.setOnFocusChangeListener((view, focused) ->
                row.setBackground(focused ? Ui.rounded(getContext(), Ui.SURFACE_HIGH, 10) : null));

        TextView mark = Ui.text(getContext(), 16, Ui.ACCENT, true);
        mark.setText(episode.watched ? "\u2713" : next ? "\u25B6" : "");
        row.addView(mark, new LinearLayout.LayoutParams(dp(28), WRAP));
        TextView name = Ui.text(getContext(), 16, episode.watched ? Ui.TEXT_MUTED : Ui.TEXT, next);
        name.setText(episode.title.isEmpty()
                ? getContext().getString(R.string.series_episode, episode.number)
                : episode.number + ". " + episode.title);
        row.addView(name, new LinearLayout.LayoutParams(0, WRAP, 1));
        TextView date = Ui.text(getContext(), 14, Ui.TEXT_MUTED, false);
        date.setText(episode.airDate);
        date.setPadding(dp(12), 0, 0, 0);
        row.addView(date);
        return row;
    }

    // Downloads

    private void loadDownloads() {
        executor.execute(() -> {
            SeasonDownloads loaded = null;
            try {
                loaded = apiClient.getSeasonDownloads(series.tmdbId);
            } catch (Exception ignored) {
                // The seasons are useful without the download state.
            }
            SeasonDownloads result = loaded;
            onMain(() -> {
                downloads = result;
                showDownload();
            });
        });
    }

    private void showDownload() {
        String watched = getContext().getString(
                R.string.series_watched, season.watchedEpisodes, season.airedEpisodes);
        boolean ready = downloads != null && SeasonDownloads.READY.equals(downloads.status);
        SeasonDownloads.Season state = ready ? downloads.season(season.number) : null;
        progress.setText(state == null || state.totalEpisodes == 0
                ? watched
                : watched + "  \u2022  " + getContext().getString(
                        R.string.series_downloaded, state.downloadedEpisodes, state.totalEpisodes));

        boolean done = requested.contains(season.number);
        boolean offer = done || requesting || state != null && !state.complete && season.airedEpisodes > 0;
        download.setVisibility(offer ? View.VISIBLE : View.GONE);
        download.setEnabled(!done && !requesting);
        download.setText(done
                ? getContext().getString(R.string.action_download_requested)
                : getContext().getString(R.string.series_download, season.number));
        if (downloads != null && "not_configured".equals(downloads.status)) {
            message.setText(R.string.series_download_not_configured);
        }
    }

    private void request() {
        int number = season.number;
        requesting = true;
        showDownload();
        message.setText(R.string.series_download_requesting);
        executor.execute(() -> {
            String status;
            try {
                status = apiClient.requestSeason(series.tmdbId, number);
            } catch (Exception exception) {
                status = "unavailable";
            }
            String result = status;
            onMain(() -> showResult(number, result));
        });
    }

    private void showResult(int number, String status) {
        requesting = false;
        int text;
        switch (status) {
            case "added":
            case "search_started":
                requested.add(number);
                text = R.string.series_download_started;
                break;
            case "already_downloaded":
                requested.add(number);
                text = R.string.series_download_exists;
                break;
            case "not_configured":
                text = R.string.series_download_not_configured;
                break;
            default:
                text = R.string.series_download_failed;
        }
        showDownload();
        if (season.number == number) {
            message.setText(text);
        }
    }

    private void onMain(Runnable work) {
        mainHandler.post(() -> {
            if (!closed) {
                work.run();
            }
        });
    }

    private LinearLayout column() {
        LinearLayout column = new LinearLayout(getContext());
        column.setOrientation(LinearLayout.VERTICAL);
        return column;
    }

    private int dp(float value) {
        return Ui.dp(getContext(), value);
    }
}
