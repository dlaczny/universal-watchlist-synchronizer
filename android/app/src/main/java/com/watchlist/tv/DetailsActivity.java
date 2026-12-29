package com.watchlist.tv;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.SharedPreferences;
import android.graphics.Color;
import android.graphics.Outline;
import android.graphics.drawable.GradientDrawable;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.text.TextUtils;
import android.text.format.DateUtils;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.ViewOutlineProvider;
import android.view.WindowManager;
import android.widget.FrameLayout;
import android.widget.HorizontalScrollView;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.TimeZone;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/** One title with a button for each app that can open it. */
public final class DetailsActivity extends Activity {
    public static final String EXTRA_ITEM = "com.watchlist.tv.ITEM";

    private static final long STATUS_INTERVAL_MS = 10_000;
    private static final int OFFER_LIMIT = 4;
    private static final int MATCH = ViewGroup.LayoutParams.MATCH_PARENT;
    private static final int WRAP = ViewGroup.LayoutParams.WRAP_CONTENT;

    private final ExecutorService apiExecutor = Executors.newSingleThreadExecutor();
    private final Handler mainHandler = new Handler(Looper.getMainLooper());

    private WatchlistApiClient apiClient;
    private RemoteImageLoader imageLoader;
    private WatchlistItem item;
    private boolean television;
    private boolean destroyed;
    private SeriesDialog seriesDialog;
    /** Episodes marked on this screen, which one press takes back. */
    private List<SeriesInfo.Episode> undoable = List.of();

    /** Null until it is read, or when the server cannot tell. */
    private Cleanup cleanup;
    private WatchlistItemDetails shownDetails;

    private ImageView backdropView;
    private ImageView posterView;
    private TextView titleView;
    private TextView metadataView;
    private TextView ratingsView;
    private LinearLayout servicesView;
    private TextView progressView;
    private LinearLayout actionsView;
    private DownloadStatusView downloadView;
    /** Movie whose download state this screen follows, or null. */
    private Integer followedMovie;
    private boolean started;
    private final Runnable readStatus = this::readStatus;
    private TextView messageView;
    private TextView overviewView;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        television = ExternalAppLauncher.isTelevision(this);
        if (television) {
            getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        }

        item = (WatchlistItem) getIntent().getSerializableExtra(EXTRA_ITEM);
        if (item == null) {
            finish();
            return;
        }

        apiClient = new WatchlistApiClient(WatchlistConfig.apiBaseUrl());
        imageLoader = new RemoteImageLoader();
        createViews();
        setContentView(television ? createTelevisionLayout() : createHandheldLayout());
        render(WatchlistItemDetails.fromItem(item));
        if (item.isOutsideLibrary()) {
            // Such a title carries everything; the backend stores no details for it.
            WatchlistItemDetails details = WatchlistItemDetails.fromItem(item);
            showMessage(restingMessage(details));
            renderActions(details);
        } else {
            fetchDetails();
        }
    }

    @Override
    protected void onStart() {
        super.onStart();
        started = true;
        readStatus();
        askAboutOpenedEpisode();
    }

    @Override
    protected void onStop() {
        started = false;
        mainHandler.removeCallbacks(readStatus);
        super.onStop();
    }

    @Override
    protected void onDestroy() {
        destroyed = true;
        mainHandler.removeCallbacksAndMessages(null);
        if (seriesDialog != null) {
            seriesDialog.dismiss();
        }
        apiExecutor.shutdownNow();
        if (imageLoader != null) {
            imageLoader.close();
        }
        super.onDestroy();
    }

    private void createViews() {
        backdropView = new ImageView(this);
        backdropView.setScaleType(ImageView.ScaleType.CENTER_CROP);

        posterView = new ImageView(this);
        posterView.setScaleType(ImageView.ScaleType.CENTER_CROP);
        posterView.setBackground(Ui.rounded(this, Ui.SURFACE, 12));
        posterView.setOutlineProvider(new ViewOutlineProvider() {
            @Override
            public void getOutline(View view, Outline outline) {
                outline.setRoundRect(0, 0, view.getWidth(), view.getHeight(), dp(12));
            }
        });
        posterView.setClipToOutline(true);

        titleView = Ui.text(this, television ? 36 : 26, Ui.TEXT, true);
        titleView.setMaxLines(television ? 2 : 4);
        titleView.setEllipsize(TextUtils.TruncateAt.END);
        metadataView = Ui.text(this, television ? 16 : 14, Ui.TEXT_MUTED, false);
        metadataView.setLineSpacing(0, 1.15f);
        metadataView.setPadding(0, dp(8), 0, 0);
        ratingsView = Ui.text(this, television ? 16 : 14, Ui.TEXT, true);
        ratingsView.setLineSpacing(0, 1.15f);
        ratingsView.setPadding(0, dp(8), 0, 0);
        servicesView = new LinearLayout(this);
        servicesView.setPadding(0, dp(12), 0, 0);
        progressView = Ui.text(this, television ? 17 : 16, Ui.TEXT, true);
        progressView.setLineSpacing(0, 1.15f);
        progressView.setVisibility(View.GONE);
        actionsView = new LinearLayout(this);
        actionsView.setOrientation(television ? LinearLayout.HORIZONTAL : LinearLayout.VERTICAL);
        downloadView = new DownloadStatusView(this, television);
        messageView = Ui.text(this, 15, Ui.TEXT_MUTED, false);
        messageView.setVisibility(View.GONE);
        overviewView = Ui.text(this, television ? 17 : 16, Color.rgb(222, 229, 237), false);
        overviewView.setLineSpacing(0, 1.2f);
        overviewView.setMaxLines(!television ? Integer.MAX_VALUE : item.series() == null ? 6 : 4);
        overviewView.setEllipsize(TextUtils.TruncateAt.END);
    }

    private View createTelevisionLayout() {
        FrameLayout root = new FrameLayout(this);
        root.setBackgroundColor(Ui.BACKGROUND);
        root.addView(backdropView, match());
        addFade(root, match(), GradientDrawable.Orientation.LEFT_RIGHT,
                Ui.transparent(Ui.BACKGROUND, 245), Ui.transparent(Ui.BACKGROUND, 220), Ui.transparent(Ui.BACKGROUND, 130));
        addFade(root, match(), GradientDrawable.Orientation.TOP_BOTTOM,
                Color.TRANSPARENT, Color.TRANSPARENT, Ui.transparent(Ui.BACKGROUND, 220));

        LinearLayout row = new LinearLayout(this);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(dp(56), dp(32), dp(56), dp(32));
        row.addView(posterView, new LinearLayout.LayoutParams(dp(230), dp(345)));
        LinearLayout column = column();
        column.setPadding(dp(40), 0, 0, 0);
        column.addView(titleView);
        column.addView(metadataView);
        column.addView(ratingsView);
        column.addView(servicesView);
        column.addView(progressView, spaced(14));
        column.addView(overviewView, spaced(18));
        // Several services and the series buttons may need more room than the screen has.
        HorizontalScrollView actionsScroll = new HorizontalScrollView(this);
        actionsScroll.setHorizontalScrollBarEnabled(false);
        actionsScroll.setFocusable(false);
        actionsScroll.addView(actionsView);
        column.addView(actionsScroll, spaced(24));
        column.addView(downloadView, spaced(12));
        column.addView(messageView, spaced(12));
        row.addView(column, new LinearLayout.LayoutParams(0, WRAP, 1));
        root.addView(row, match());
        return root;
    }

    private View createHandheldLayout() {
        FrameLayout page = new FrameLayout(this);
        int backdropHeight = Math.min(
                getResources().getDisplayMetrics().widthPixels * 3 / 4,
                dp(380));
        FrameLayout.LayoutParams backdropParams = new FrameLayout.LayoutParams(MATCH, backdropHeight);
        page.addView(backdropView, backdropParams);
        addFade(page, new FrameLayout.LayoutParams(backdropParams), GradientDrawable.Orientation.TOP_BOTTOM,
                Ui.transparent(Ui.BACKGROUND, 120), Ui.transparent(Ui.BACKGROUND, 50), Ui.BACKGROUND);

        LinearLayout column = column();
        column.setPadding(dp(16), backdropHeight - dp(96), dp(16), dp(32));
        LinearLayout heading = new LinearLayout(this);
        heading.setGravity(Gravity.BOTTOM);
        heading.addView(posterView, new LinearLayout.LayoutParams(dp(116), dp(174)));
        LinearLayout titles = column();
        titles.setPadding(dp(16), 0, 0, 0);
        titles.addView(titleView);
        titles.addView(metadataView);
        titles.addView(servicesView);
        heading.addView(titles, new LinearLayout.LayoutParams(0, WRAP, 1));
        column.addView(heading);
        column.addView(ratingsView, spaced(8));
        column.addView(progressView, spaced(14));
        column.addView(actionsView, spaced(22));
        column.addView(downloadView, spaced(6));
        column.addView(messageView, spaced(6));
        column.addView(overviewView, spaced(14));
        page.addView(column, new FrameLayout.LayoutParams(MATCH, WRAP));

        ScrollView scroll = new ScrollView(this);
        scroll.setVerticalScrollBarEnabled(false);
        scroll.setClipToPadding(false);
        scroll.addView(page);

        ImageView back = new ImageView(this);
        back.setImageResource(R.drawable.ic_back);
        back.setContentDescription(getString(R.string.action_back));
        back.setScaleType(ImageView.ScaleType.CENTER);
        back.setBackground(Ui.ripple(this, Ui.rounded(this, Ui.transparent(Ui.BACKGROUND, 170), 22), 22));
        back.setOnClickListener(view -> finish());
        FrameLayout.LayoutParams backParams = new FrameLayout.LayoutParams(dp(44), dp(44));

        FrameLayout root = new FrameLayout(this);
        root.setBackgroundColor(Ui.BACKGROUND);
        root.addView(scroll, match());
        root.addView(back, backParams);
        root.setSystemUiVisibility(View.SYSTEM_UI_FLAG_LAYOUT_STABLE | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN);
        root.setOnApplyWindowInsetsListener((view, insets) -> {
            root.setPadding(insets.getSystemWindowInsetLeft(), 0, insets.getSystemWindowInsetRight(), 0);
            scroll.setPadding(0, 0, 0, insets.getSystemWindowInsetBottom());
            backParams.setMargins(dp(12), insets.getSystemWindowInsetTop() + dp(8), 0, 0);
            back.setLayoutParams(backParams);
            return insets;
        });
        return root;
    }

    private void fetchDetails() {
        showMessage(getString(R.string.message_loading));
        apiExecutor.execute(() -> {
            try {
                WatchlistItemDetails details = apiClient.getWatchlistItemDetails(item.id());
                Cleanup loaded = loadCleanup();
                onMain(() -> {
                    cleanup = loaded;
                    render(details);
                    showMessage(restingMessage(details));
                    renderActions(details);
                    offerNextSeason(details);
                });
            } catch (Exception exception) {
                onMain(() -> {
                    showMessage(getString(R.string.message_detail_backend_error));
                    renderActions(WatchlistItemDetails.fromItem(item));
                });
            }
        });
    }

    private Cleanup loadCleanup() {
        try {
            return apiClient.getCleanup();
        } catch (Exception exception) {
            return null;
        }
    }

    private String restingMessage(WatchlistItemDetails details) {
        long removeAt = cleanup == null ? 0 : cleanup.removeAt(item);
        if (removeAt > 0) {
            Map<Long, String> days = cleanup.episodesByDay(item, TimeZone.getDefault());
            if (days.isEmpty()) {
                return getString(R.string.cleanup_scheduled, day(removeAt));
            }
            // Only some episodes of a series may go, and not all on the same day.
            StringBuilder text = new StringBuilder(getString(R.string.cleanup_scheduled_episodes));
            for (Map.Entry<Long, String> entry : days.entrySet()) {
                text.append('\n').append(day(entry.getKey())).append(": ").append(entry.getValue());
            }
            return text.append('\n').append(getString(R.string.cleanup_keep_help)).toString();
        }
        if (details.isPlexOnly()) {
            return getString(R.string.message_plex_only_detail);
        }
        if (details.isInLibrary()) {
            return "";
        }
        List<String> lines = new ArrayList<>();
        if (item.isOutsideLibrary()) {
            lines.add(getString(R.string.message_outside_library));
        }
        MarketOffers offers = item.facts().offers;
        addOffers(lines, R.string.offers_subscription, offers.subscription);
        addOffers(lines, R.string.offers_free, offers.free);
        addOffers(lines, R.string.offers_rent_or_buy, offers.rentOrBuy);
        return TextUtils.join("\n", lines);
    }

    private void addOffers(List<String> lines, int label, List<String> services) {
        if (!services.isEmpty()) {
            lines.add(getString(label, TextUtils.join(", ", services.subList(0, Math.min(OFFER_LIMIT, services.size())))));
        }
    }

    private String day(long time) {
        return DateUtils.formatDateTime(this, time, DateUtils.FORMAT_SHOW_DATE | DateUtils.FORMAT_NO_YEAR);
    }

    private void onMain(Runnable work) {
        mainHandler.post(() -> {
            if (!destroyed) {
                work.run();
            }
        });
    }

    private void render(WatchlistItemDetails details) {
        titleView.setText(details.title());
        String metadata = details.metadataSummary(Ui.genreNames(this, details.genres()));
        metadataView.setText(metadata);
        metadataView.setVisibility(metadata.isEmpty() ? View.GONE : View.VISIBLE);
        String ratings = item.facts().ratingsSummary(4);
        ratingsView.setText(ratings);
        ratingsView.setVisibility(ratings.isEmpty() ? View.GONE : View.VISIBLE);
        Ui.showServices(servicesView, item);
        renderProgress(details);
        overviewView.setText(details.overview() == null || details.overview().isEmpty()
                ? getString(R.string.message_no_description)
                : details.overview());
        imageLoader.load(backdropView, details.backdropUrl(), Math.min(1280, getResources().getDisplayMetrics().widthPixels), null);
        imageLoader.load(posterView, details.posterUrl(), dp(television ? 230 : 116), null);
    }

    private void renderProgress(WatchlistItemDetails details) {
        SeriesInfo series = details.series();
        progressView.setVisibility(series == null ? View.GONE : View.VISIBLE);
        if (series == null) {
            return;
        }
        String watched = getString(R.string.series_watched, series.watchedEpisodes, series.airedEpisodes);
        if (series.next == null) {
            progressView.setText(watched);
            return;
        }
        String text = getString(R.string.series_next, series.next.label()) + "\n" + watched;
        // A service may have only some seasons, so its badge alone does not mean the next episode is there.
        if (!details.isInLibrary() && details.streamingLinks().isEmpty() && !Catalog.services(item).isEmpty()) {
            text += "\n" + getString(R.string.series_no_link, series.next.code());
        }
        progressView.setText(text);
    }

    private void renderActions(WatchlistItemDetails details) {
        shownDetails = details;
        actionsView.removeAllViews();
        if (details.isInLibrary()) {
            boolean plezy = ExternalAppLauncher.playsInPlezy(this, details);
            addAction(
                    getString(plezy ? R.string.action_play_plezy : R.string.action_open_plex),
                    Catalog.PLEX,
                    plezy ? "Plezy" : "Plex",
                    () -> ExternalAppLauncher.openLibraryItem(this, details));
        }
        for (StreamingLink link : details.streamingLinks()) {
            String service = Catalog.serviceKey(link.providerName());
            String name = Ui.serviceName(this, service);
            if (name.equals(service)) {
                name = link.providerName();
            }
            String appName = name;
            addAction(
                    getString(R.string.action_open_in, name),
                    service,
                    appName,
                    () -> openStreamingLink(details, link));
        }
        if (details.series() != null && !details.series().seasons.isEmpty()) {
            TextView seasons = Ui.button(this, getString(R.string.series_seasons), Ui.SURFACE_HIGH, Ui.TEXT);
            seasons.setOnClickListener(view -> {
                seriesDialog = new SeriesDialog(this, television, details, apiClient,
                        cleanup != null && cleanup.enabled, this::showChanged);
                seriesDialog.show();
            });
            addButton(seasons);
        }
        addWatchedAction(details.series());
        addKeepAction(details);
        if (!Catalog.isSeries(item)
                && !details.isInLibrary()
                && details.streamingLinks().isEmpty()
                && item.facts().tmdbId != null) {
            if (item.isOutsideLibrary()) {
                addDownloadAction(item.facts().tmdbId);
            }
            followedMovie = item.facts().tmdbId;
            readStatus();
        }
        if (Catalog.isSeries(item)
                && item.isOutsideLibrary()
                && !details.isInLibrary()
                && details.streamingLinks().isEmpty()
                && item.facts().tmdbId != null) {
            readFirstSeason(item.facts().tmdbId);
        }
        if (television && actionsView.getChildCount() > 0) {
            actionsView.getChildAt(0).requestFocus();
        }
    }

    // Watched episodes

    private boolean openStreamingLink(WatchlistItemDetails details, StreamingLink link) {
        boolean opened = ExternalAppLauncher.openStreamingLink(this, link);
        if (opened && details.series() != null && details.series().next != null) {
            PendingEpisode.save(this, item.id(), details.series().next);
        }
        return opened;
    }

    private void askAboutOpenedEpisode() {
        SeriesInfo.Episode episode = item.series() == null ? null : PendingEpisode.take(this, item.id());
        if (episode == null) {
            return;
        }
        new AlertDialog.Builder(this, android.R.style.Theme_DeviceDefault_Dialog_Alert)
                .setTitle(getString(R.string.watched_question, episode.code()))
                .setMessage(episode.title)
                .setPositiveButton(R.string.watched_yes, (dialog, which) -> mark(List.of(episode), false))
                .setNegativeButton(R.string.watched_no, null)
                .show();
    }

    private void addWatchedAction(SeriesInfo series) {
        if (series == null) {
            return;
        }
        if (!undoable.isEmpty()) {
            TextView undo = Ui.button(this, getString(R.string.watched_undo), Ui.SURFACE_HIGH, Ui.TEXT);
            undo.setOnClickListener(view -> mark(undoable, true));
            addButton(undo);
        } else if (series.next != null && series.next.canMark(SeriesInfo.today())) {
            TextView watched = Ui.button(
                    this, getString(R.string.watched_next, series.next.code()), Ui.SURFACE_HIGH, Ui.TEXT);
            watched.setOnClickListener(view -> mark(List.of(series.next), false));
            addButton(watched);
        }
    }

    /** Titles on the disk can be protected from the automatic deletion. */
    private void addKeepAction(WatchlistItemDetails details) {
        if (cleanup == null || !details.isInLibrary() || Cleanup.key(item) == null) {
            return;
        }
        boolean kept = cleanup.isKept(item);
        TextView button = Ui.button(
                this, getString(kept ? R.string.cleanup_kept : R.string.cleanup_keep), Ui.SURFACE_HIGH, Ui.TEXT);
        button.setOnClickListener(view -> {
            boolean keep = !cleanup.isKept(item);
            button.setEnabled(false);
            apiExecutor.execute(() -> {
                boolean saved;
                try {
                    apiClient.setKept(item, keep);
                    saved = true;
                } catch (Exception exception) {
                    saved = false;
                }
                boolean result = saved;
                onMain(() -> {
                    button.setEnabled(true);
                    if (!result) {
                        showMessage(getString(R.string.cleanup_failed));
                        return;
                    }
                    cleanup.setKept(item, keep);
                    button.setText(keep ? R.string.cleanup_kept : R.string.cleanup_keep);
                    showMessage(keep ? getString(R.string.cleanup_kept_message) : restingMessage(details));
                    MainActivity.reloadOnReturn();
                });
            });
        });
        addButton(button);
        if (cleanup.enabled && cleanup.removeAt(item) == 0) {
            TextView delete = Ui.button(this, getString(R.string.removal_action), Ui.SURFACE_HIGH, Ui.TEXT);
            delete.setOnClickListener(view -> RemovalDialog.show(this, details.title(), this::requestRemoval));
            addButton(delete);
        }
    }

    private void requestRemoval() {
        showMessage(getString(R.string.removal_saving));
        apiExecutor.execute(() -> {
            String status;
            Cleanup loaded = null;
            try {
                status = apiClient.requestRemoval(item.series() != null, Cleanup.tmdbId(item), null, null);
                loaded = loadCleanup();
            } catch (Exception exception) {
                status = "unavailable";
            }
            String result = status;
            Cleanup changed = loaded;
            onMain(() -> {
                MainActivity.reloadOnReturn();
                showMessage(getString(RemovalDialog.message(result)));
                if (changed != null) {
                    cleanup = changed;
                    renderActions(shownDetails);
                }
            });
        });
    }

    private void mark(List<SeriesInfo.Episode> episodes, boolean takeBack) {
        showMessage(getString(R.string.watched_saving));
        apiExecutor.execute(() -> {
            WatchedChange change;
            WatchlistItemDetails details = null;
            try {
                change = apiClient.changeWatched(item.series().tmdbId, episodes, takeBack);
                details = apiClient.getWatchlistItemDetails(item.id());
            } catch (Exception exception) {
                change = new WatchedChange("unavailable", List.of());
            }
            WatchedChange result = change;
            WatchlistItemDetails loaded = details;
            onMain(() -> {
                if (result.isSaved()) {
                    undoable = takeBack ? List.of() : result.episodes;
                }
                if (loaded != null) {
                    showChanged(loaded);
                }
                if (loaded != null && result.isSaved() && !takeBack) {
                    offerNextSeason(loaded);
                }
                showMessage(result.isSaved() && takeBack
                        ? getString(R.string.watched_undone)
                        : getString(result.message(), result.episodes.size()));
            });
        });
    }

    /** Asks once for each season, and never when the series can be streamed. */
    private void offerNextSeason(WatchlistItemDetails details) {
        SeriesInfo series = details.series();
        int number = series == null || !details.streamingLinks().isEmpty()
                ? 0
                : series.seasonToOffer(SeriesInfo.today());
        SharedPreferences asked = getSharedPreferences("offered_seasons", MODE_PRIVATE);
        String key = item.id() + ":" + number;
        if (number == 0 || asked.contains(key)) {
            return;
        }
        apiExecutor.execute(() -> {
            SeasonDownloads downloads;
            try {
                downloads = apiClient.getSeasonDownloads(series.tmdbId);
            } catch (Exception exception) {
                return;
            }
            if (!downloads.canOffer(number)) {
                return;
            }
            int aired = 0;
            for (SeriesInfo.Season season : series.seasons) {
                aired = season.number == number ? season.airedEpisodes : aired;
            }
            int episodes = aired;
            int gigabytes = downloads.missingGigabytes(number, episodes);
            onMain(() -> {
                if (!started) {
                    return;
                }
                asked.edit().putBoolean(key, true).apply();
                new AlertDialog.Builder(this, android.R.style.Theme_DeviceDefault_Dialog_Alert)
                        .setTitle(getString(R.string.series_offer, number))
                        .setMessage(gigabytes == 0
                                ? details.title()
                                : details.title() + " " + getString(R.string.series_download_size, episodes, gigabytes))
                        .setPositiveButton(R.string.action_download, (dialog, which) -> requestSeason(series.tmdbId, number))
                        .setNegativeButton(R.string.series_offer_no, null)
                        .show();
            });
        });
    }

    /** A series that the user does not follow can start with its first season. */
    private void readFirstSeason(int tmdbId) {
        apiExecutor.execute(() -> {
            SeasonDownloads downloads;
            try {
                downloads = apiClient.getSeasonDownloads(tmdbId);
            } catch (Exception exception) {
                return;
            }
            SeasonDownloads.Season first = downloads.season(1);
            boolean canOffer = downloads.canOffer(1);
            onMain(() -> {
                if (canOffer) {
                    addFirstSeasonAction(tmdbId, (int) Math.ceil(downloads.episodeBytes / 1e9));
                } else if (first != null && (first.monitored || first.complete)) {
                    showMessage(getString(R.string.series_download_exists));
                }
            });
        });
    }

    private void addFirstSeasonAction(int tmdbId, int episodeGigabytes) {
        TextView button = Ui.button(this, getString(R.string.series_download, 1), Ui.ACCENT, Ui.BACKGROUND);
        button.setOnClickListener(view -> new AlertDialog.Builder(this, android.R.style.Theme_DeviceDefault_Dialog_Alert)
                .setTitle(getString(R.string.series_offer, 1))
                .setMessage(episodeGigabytes == 0
                        ? item.title()
                        : item.title() + " " + getString(R.string.series_episode_size, episodeGigabytes))
                .setPositiveButton(R.string.action_download, (dialog, which) -> {
                    button.setEnabled(false);
                    requestSeason(tmdbId, 1);
                })
                .setNegativeButton(R.string.series_offer_no, null)
                .show());
        addButton(button);
        if (television) {
            button.requestFocus();
        }
    }

    private void requestSeason(int tmdbId, int number) {
        showMessage(getString(R.string.series_download_requesting));
        apiExecutor.execute(() -> {
            String status;
            try {
                status = apiClient.requestSeason(tmdbId, number);
            } catch (Exception exception) {
                status = "unavailable";
            }
            boolean accepted = "added".equals(status) || "search_started".equals(status);
            onMain(() -> showMessage(getString(
                    accepted ? R.string.series_download_started : R.string.series_download_failed)));
        });
    }

    private void showChanged(WatchlistItemDetails details) {
        MainActivity.reloadOnReturn();
        render(details);
        renderActions(details);
    }

    /** Shows the download state and keeps it current while the screen is visible. */
    private void readStatus() {
        mainHandler.removeCallbacks(readStatus);
        if (followedMovie == null || !started) {
            return;
        }
        int tmdbId = followedMovie;
        apiExecutor.execute(() -> {
            DownloadStatus status;
            try {
                status = apiClient.getMovieStatus(tmdbId);
            } catch (Exception exception) {
                // Keep what is shown and try again later.
                status = null;
            }
            DownloadStatus result = status;
            onMain(() -> {
                if (result != null) {
                    showDownloadStatus(result);
                }
                if (started && (result == null || result.isActive())) {
                    mainHandler.removeCallbacks(readStatus);
                    mainHandler.postDelayed(readStatus, STATUS_INTERVAL_MS);
                }
            });
        });
    }

    private void showDownloadStatus(DownloadStatus status) {
        downloadView.show(status);
        if (status.isRequested() && item.isOutsideLibrary()) {
            // The state replaces the button and the note that the title is nowhere.
            actionsView.removeAllViews();
            showMessage("");
        }
    }

    private void addDownloadAction(int tmdbId) {
        TextView button = Ui.button(this, getString(R.string.action_download), Ui.ACCENT, Ui.BACKGROUND);
        button.setOnClickListener(view -> {
            button.setEnabled(false);
            showMessage(getString(R.string.download_requesting));
            apiExecutor.execute(() -> {
                String status;
                try {
                    status = apiClient.requestMovie(tmdbId);
                } catch (Exception exception) {
                    status = "unavailable";
                }
                String result = status;
                onMain(() -> showDownloadResult(button, result));
            });
        });
        addButton(button);
    }

    private void showDownloadResult(TextView button, String status) {
        switch (status) {
            case "added":
            case "search_started":
            case "already_downloaded":
                button.setText(R.string.action_download_requested);
                showMessage(getString(R.string.download_started));
                readStatus();
                break;
            case "not_configured":
                button.setEnabled(true);
                showMessage(getString(R.string.download_not_configured));
                break;
            default:
                button.setEnabled(true);
                showMessage(getString(R.string.download_failed));
        }
    }

    private void showMessage(String message) {
        messageView.setText(message);
        messageView.setVisibility(message.isEmpty() ? View.GONE : View.VISIBLE);
    }

    private void addAction(String label, String service, String appName, Opener open) {
        TextView button = Ui.button(this, label, Ui.serviceColor(service), Ui.serviceTextColor(service));
        button.setOnClickListener(view -> showMessage(
                open.open() ? "" : getString(R.string.message_app_not_opened, appName)));
        addButton(button);
    }

    private void addButton(TextView button) {
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(television ? WRAP : MATCH, dp(52));
        params.setMargins(0, 0, dp(television ? 14 : 0), dp(television ? 0 : 10));
        actionsView.addView(button, params);
    }

    /** Opens another app and reports whether that worked. */
    private interface Opener {
        boolean open();
    }

    private LinearLayout column() {
        LinearLayout column = new LinearLayout(this);
        column.setOrientation(LinearLayout.VERTICAL);
        return column;
    }

    private void addFade(
            FrameLayout parent,
            FrameLayout.LayoutParams params,
            GradientDrawable.Orientation orientation,
            int... colors) {
        View fade = new View(this);
        fade.setBackground(Ui.fade(orientation, colors));
        parent.addView(fade, params);
    }

    private LinearLayout.LayoutParams spaced(int topDp) {
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(MATCH, WRAP);
        params.topMargin = dp(topDp);
        return params;
    }

    private static FrameLayout.LayoutParams match() {
        return new FrameLayout.LayoutParams(MATCH, MATCH);
    }

    private int dp(float value) {
        return Ui.dp(this, value);
    }
}
