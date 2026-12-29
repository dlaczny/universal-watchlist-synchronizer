package com.watchlist.tv;

import android.app.Activity;
import android.app.AlertDialog;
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
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/** Full-screen seasons and episodes of a series, to mark episodes as watched and to download a season. */
final class SeriesDialog extends Dialog {
    private static final long STATUS_INTERVAL_MS = 10_000;
    private static final int MATCH = ViewGroup.LayoutParams.MATCH_PARENT;
    private static final int WRAP = ViewGroup.LayoutParams.WRAP_CONTENT;

    private final ExecutorService executor = Executors.newSingleThreadExecutor();
    private final Handler mainHandler = new Handler(Looper.getMainLooper());
    private final WatchlistApiClient apiClient;
    private final String itemId;
    private final Listener listener;
    private final String today = SeriesInfo.today();
    private final int edge;
    private final LinearLayout chips;
    private final LinearLayout episodes;
    private final ScrollView episodeScroll;
    private final TextView progress;
    private final TextView message;
    private final TextView download;
    private final TextView markSeason;
    private final TextView saveSelected;
    private final TextView undo;
    private final TextView delete;
    private final boolean canDelete;
    /** Ticked episodes while several are being chosen, otherwise null. */
    private List<SeriesInfo.Episode> selected;
    private List<SeriesInfo.Episode> undoable = new ArrayList<>();
    private SeriesInfo series;
    private boolean saving;
    private final DownloadStatusView statusView;
    private final Runnable readStatus = this::readStatus;
    private final Set<Integer> requested = new HashSet<>();
    private SeriesInfo.Season season;
    private SeasonDownloads downloads;
    private boolean requesting;
    private boolean closed;

    /** Hears about the series after its watched episodes changed. */
    interface Listener {
        void onChanged(WatchlistItemDetails details);
    }

    SeriesDialog(
            Activity activity,
            boolean television,
            WatchlistItemDetails details,
            WatchlistApiClient apiClient,
            boolean canDelete,
            Listener listener) {
        super(activity, android.R.style.Theme_Black_NoTitleBar);
        series = details.series();
        itemId = details.id();
        this.listener = listener;
        this.apiClient = apiClient;
        this.canDelete = canDelete;
        edge = dp(television ? 48 : 16);

        LinearLayout root = column();
        root.setBackgroundColor(Ui.BACKGROUND);
        root.setFitsSystemWindows(true);
        TextView heading = Ui.singleLine(Ui.text(activity, 26, Ui.TEXT, true));
        heading.setText(details.title());
        heading.setPadding(edge, dp(television ? 24 : 16), edge, dp(10));
        root.addView(heading);

        chips = new LinearLayout(activity);
        chips.setPadding(edge, 0, edge, 0);
        HorizontalScrollView chipScroll = new HorizontalScrollView(activity);
        chipScroll.setHorizontalScrollBarEnabled(false);
        chipScroll.setFocusable(false);
        chipScroll.addView(chips);
        root.addView(chipScroll);

        progress = Ui.text(activity, 15, Ui.TEXT_MUTED, true);
        progress.setPadding(edge, dp(12), edge, dp(8));
        root.addView(progress);
        LinearLayout bar = new LinearLayout(activity);
        bar.setPadding(edge, 0, edge, 0);
        HorizontalScrollView barScroll = new HorizontalScrollView(activity);
        barScroll.setHorizontalScrollBarEnabled(false);
        barScroll.setFocusable(false);
        barScroll.addView(bar);
        root.addView(barScroll);
        saveSelected = addBarButton(bar, Ui.ACCENT, Ui.BACKGROUND, () -> mark(selected, false));
        undo = addBarButton(bar, Ui.ACCENT, Ui.BACKGROUND, () -> mark(undoable, true));
        undo.setText(R.string.watched_undo);
        download = addBarButton(bar, Ui.SURFACE_HIGH, Ui.TEXT, this::request);
        markSeason = addBarButton(bar, Ui.SURFACE_HIGH, Ui.TEXT, () -> mark(SeriesInfo.unwatched(season, today), false));
        markSeason.setText(R.string.watched_season);
        delete = addBarButton(bar, Ui.SURFACE_HIGH, Ui.TEXT, () -> askToDelete(null));
        delete.setText(R.string.removal_season);
        message = Ui.text(activity, 15, Ui.TEXT_MUTED, false);
        message.setPadding(edge, dp(8), edge, dp(8));
        root.addView(message);

        statusView = new DownloadStatusView(activity, television);
        statusView.setPadding(edge, 0, edge, dp(8));
        root.addView(statusView);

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
                // After the first layout, or the remote would start on the first season.
                chipScroll.post(() -> {
                    chipScroll.scrollTo(Math.max(0, chip.getLeft() - edge), 0);
                    chip.requestFocus();
                });
            }
        }
        select(current);
        loadDownloads();
    }

    @Override
    protected void onStop() {
        closed = true;
        mainHandler.removeCallbacks(readStatus);
        executor.shutdown();
        super.onStop();
    }

    @Override
    public void onBackPressed() {
        if (selected == null) {
            super.onBackPressed();
        } else {
            selected = null;
            showEpisodes(false);
        }
    }

    private TextView addBarButton(LinearLayout bar, int fill, int textColor, Runnable action) {
        TextView button = Ui.button(getContext(), "", fill, textColor);
        button.setTextSize(15);
        button.setOnClickListener(view -> action.run());
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(WRAP, dp(44));
        params.setMarginEnd(dp(8));
        bar.addView(button, params);
        return button;
    }

    private TextView addChip(SeriesInfo.Season option) {
        TextView chip = Ui.button(
                getContext(), getContext().getString(R.string.series_season, option.number), Ui.SURFACE_HIGH, Ui.TEXT);
        chip.setTag(option.number);
        chip.setTextSize(15);
        chip.setPadding(dp(16), 0, dp(16), 0);
        int number = option.number;
        chip.setOnClickListener(view -> select(find(number)));
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(WRAP, dp(42));
        params.setMarginEnd(dp(8));
        chips.addView(chip, params);
        return chip;
    }

    private SeriesInfo.Season find(int number) {
        for (SeriesInfo.Season option : series.seasons) {
            if (option.number == number) {
                return option;
            }
        }
        return season;
    }

    private void select(SeriesInfo.Season option) {
        season = option;
        for (int index = 0; index < chips.getChildCount(); index++) {
            TextView chip = (TextView) chips.getChildAt(index);
            boolean on = Integer.valueOf(option.number).equals(chip.getTag());
            Ui.styleButton(chip, on ? Ui.ACCENT : Ui.SURFACE_HIGH, on ? Ui.BACKGROUND : Ui.TEXT);
        }
        episodeScroll.scrollTo(0, 0);
        message.setText("");
        statusView.setVisibility(View.GONE);
        showEpisodes(false);
        readStatus();
    }

    /** Draws the season again, and keeps the remote on the same episode when asked to. */
    private void showEpisodes(boolean keepFocus) {
        int focused = keepFocus ? episodes.indexOfChild(episodes.getFocusedChild()) : -1;
        episodes.removeAllViews();
        for (SeriesInfo.Episode episode : season.episodes) {
            episodes.addView(episodeRow(episode));
        }
        if (focused >= 0 && focused < episodes.getChildCount()) {
            episodes.getChildAt(focused).requestFocus();
        }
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
        boolean canMark = episode.canMark(today);
        mark.setText(episode.watched
                ? "\u2713"
                : selected != null && canMark
                        ? selected.contains(episode) ? "\u2611" : "\u2610"
                        : next ? "\u25B6" : "");
        if (canMark || hasFiles()) {
            row.setOnClickListener(view -> onEpisode(episode));
        }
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

    // Watched episodes

    private void onEpisode(SeriesInfo.Episode episode) {
        if (saving) {
            return;
        }
        boolean canMark = episode.canMark(today);
        if (selected != null) {
            if (!canMark) {
                return;
            }
            if (!selected.remove(episode)) {
                selected.add(episode);
            }
            showEpisodes(true);
            return;
        }
        List<CharSequence> labels = new ArrayList<>();
        List<Runnable> actions = new ArrayList<>();
        if (canMark) {
            List<SeriesInfo.Episode> before = series.unwatchedUpTo(episode, today);
            labels.add(getContext().getString(R.string.watched_one));
            actions.add(() -> mark(List.of(episode), false));
            if (before.size() > 1) {
                labels.add(getContext().getString(R.string.watched_up_to, before.size()));
                actions.add(() -> mark(before, false));
            }
            labels.add(getContext().getString(R.string.watched_choose));
            actions.add(() -> {
                selected = new ArrayList<>(List.of(episode));
                message.setText(R.string.watched_choose_help);
                showEpisodes(true);
            });
        }
        if (hasFiles()) {
            labels.add(getContext().getString(R.string.removal_episode));
            actions.add(() -> askToDelete(episode));
        }
        new AlertDialog.Builder(getContext(), android.R.style.Theme_DeviceDefault_Dialog_Alert)
                .setTitle(episode.label())
                .setItems(labels.toArray(new CharSequence[0]), (dialog, index) -> actions.get(index).run())
                .show();
    }

    // Deleting

    private boolean hasFiles() {
        SeasonDownloads.Season state = downloads == null ? null : downloads.season(season.number);
        return canDelete && state != null && state.downloadedEpisodes > 0;
    }

    /** Asks about one episode, or about the whole season without one. */
    private void askToDelete(SeriesInfo.Episode episode) {
        int number = season.number;
        String title = episode == null
                ? getContext().getString(R.string.series_season, number)
                : episode.label();
        RemovalDialog.show(getContext(), title, () -> {
            message.setText(R.string.removal_saving);
            executor.execute(() -> {
                String status;
                try {
                    status = apiClient.requestRemoval(
                            true, series.tmdbId, number, episode == null ? null : episode.number);
                } catch (Exception exception) {
                    status = "unavailable";
                }
                int result = RemovalDialog.message(status);
                onMain(() -> {
                    MainActivity.reloadOnReturn();
                    message.setText(result);
                });
            });
        });
    }

    private void mark(List<SeriesInfo.Episode> marked, boolean takeBack) {
        if (saving || marked == null || marked.isEmpty()) {
            return;
        }
        saving = true;
        selected = null;
        MainActivity.reloadOnReturn();
        message.setText(R.string.watched_saving);
        showEpisodes(true);
        executor.execute(() -> {
            WatchedChange change;
            WatchlistItemDetails details = null;
            try {
                change = apiClient.changeWatched(series.tmdbId, marked, takeBack);
                details = apiClient.getWatchlistItemDetails(itemId);
            } catch (Exception exception) {
                change = new WatchedChange("unavailable", List.of());
            }
            WatchedChange result = change;
            WatchlistItemDetails loaded = details;
            onMain(() -> showChange(result, loaded, takeBack));
        });
    }

    private void showChange(WatchedChange change, WatchlistItemDetails details, boolean takeBack) {
        saving = false;
        if (change.isSaved()) {
            undoable = takeBack ? new ArrayList<>() : change.episodes;
        }
        if (details != null && details.series() != null) {
            series = details.series();
            season = find(season.number);
            listener.onChanged(details);
            // The watched episodes decide which season may be requested.
            loadDownloads();
        }
        message.setText(change.isSaved() && takeBack
                ? getContext().getString(R.string.watched_undone)
                : getContext().getString(change.message(), change.episodes.size()));
        showEpisodes(true);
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
                // The rows open a menu only when the season has files.
                showEpisodes(true);
                readStatus();
            });
        });
    }

    /** Follows a requested season while this screen is open. */
    private void readStatus() {
        mainHandler.removeCallbacks(readStatus);
        int number = season.number;
        SeasonDownloads.Season state = downloads == null ? null : downloads.season(number);
        if (closed || !requested.contains(number) && (state == null || state.complete || !state.monitored)) {
            return;
        }
        executor.execute(() -> {
            DownloadStatus loaded;
            try {
                loaded = apiClient.getSeasonStatus(series.tmdbId, number);
            } catch (Exception exception) {
                // Keep what is shown and try again later.
                loaded = null;
            }
            DownloadStatus status = loaded;
            onMain(() -> {
                if (season.number != number) {
                    return;
                }
                if (status != null) {
                    statusView.show(status);
                    if (status.isRequested()) {
                        message.setText("");
                    }
                }
                if (status == null || status.isActive()) {
                    mainHandler.removeCallbacks(readStatus);
                    mainHandler.postDelayed(readStatus, STATUS_INTERVAL_MS);
                }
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

        saveSelected.setVisibility(selected == null ? View.GONE : View.VISIBLE);
        if (selected != null) {
            saveSelected.setText(getContext().getString(R.string.watched_save_selected, selected.size()));
            saveSelected.setEnabled(!selected.isEmpty());
        }
        undo.setVisibility(selected == null && !undoable.isEmpty() ? View.VISIBLE : View.GONE);
        undo.setEnabled(!saving);
        markSeason.setVisibility(
                selected == null && !SeriesInfo.unwatched(season, today).isEmpty() ? View.VISIBLE : View.GONE);
        markSeason.setEnabled(!saving);
        delete.setVisibility(selected == null && hasFiles() ? View.VISIBLE : View.GONE);

        boolean done = requested.contains(season.number);
        boolean missing = state != null && !state.complete && season.airedEpisodes > 0;
        boolean allowed = ready && season.number <= downloads.maxSeason;
        boolean offer = done || requesting || missing && allowed;
        download.setVisibility(offer && selected == null ? View.VISIBLE : View.GONE);
        download.setEnabled(!done && !requesting);
        download.setText(done
                ? getContext().getString(R.string.action_download_requested)
                : downloadLabel());
        if (missing && !allowed && selected == null && message.length() == 0) {
            message.setText(R.string.series_download_too_far);
        }
        if (downloads != null && "not_configured".equals(downloads.status)) {
            message.setText(R.string.series_download_not_configured);
        }
    }

    private String downloadLabel() {
        String label = getContext().getString(R.string.series_download, season.number);
        int gigabytes = downloads == null ? 0 : downloads.missingGigabytes(season.number, season.airedEpisodes);
        return gigabytes == 0
                ? label
                : label + " " + getContext().getString(R.string.series_download_size, season.airedEpisodes, gigabytes);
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
            case "too_far_ahead":
                text = R.string.series_download_too_far;
                break;
            default:
                text = R.string.series_download_failed;
        }
        showDownload();
        if (season.number == number) {
            message.setText(text);
            readStatus();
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
