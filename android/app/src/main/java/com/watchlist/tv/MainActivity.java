package com.watchlist.tv;

import android.app.Activity;
import android.content.Intent;
import android.graphics.Color;
import android.graphics.drawable.ColorDrawable;
import android.graphics.drawable.GradientDrawable;
import android.net.http.HttpResponseCache;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.text.Editable;
import android.text.InputType;
import android.text.TextUtils;
import android.text.TextWatcher;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowManager;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputMethodManager;
import android.widget.AbsListView;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.GridView;
import android.widget.HorizontalScrollView;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;
import java.io.File;
import java.io.IOException;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.RejectedExecutionException;

/** Home, Browse, and Search. A bottom bar switches them on phones, a left rail on TV. */
public final class MainActivity extends Activity {
    private static final String STATE_SECTION = "section";
    private static final String STATE_FILTER = "filter";
    private static final String STATE_ALPHABETICAL = "alphabetical";
    private static final String STATE_QUERY = "query";
    private static final int MATCH = ViewGroup.LayoutParams.MATCH_PARENT;
    private static final int WRAP = ViewGroup.LayoutParams.WRAP_CONTENT;
    private static final int HOME = 0;
    private static final int BROWSE = 1;
    private static final int SEARCH = 2;
    private static final int ROW_LIMIT = 20;
    private static final int TV_RAIL_DP = 92;
    private static final int TV_HERO_DP = 236;
    private static final long RELOAD_AFTER_MS = 10 * 60 * 1000;
    private static final long DAY_MS = 24 * 60 * 60 * 1000;

    // Survives rotation, so the screen does not start empty.
    private static List<WatchlistItem> items = List.of();
    private static long loadedAt;

    private final ExecutorService apiExecutor = Executors.newSingleThreadExecutor();
    private final Handler mainHandler = new Handler(Looper.getMainLooper());
    private final LinearLayout[] navigationItems = new LinearLayout[3];

    private WatchlistApiClient apiClient;
    private RemoteImageLoader imageLoader;
    private boolean television;
    private boolean destroyed;
    private boolean loading;
    private boolean failed;
    private boolean availabilityRefreshed;
    private int section = HOME;
    private String filter = Catalog.FILTER_ALL;
    private boolean alphabetical;
    private String query = "";
    private int topInset;

    private FrameLayout content;
    private LinearLayout navigation;
    private PosterAdapter gridAdapter;
    private TextView gridMessage;
    private Runnable updateGrid;

    private ImageView heroBackdrop;
    private TextView heroTitle;
    private TextView heroMeta;
    private TextView heroOverview;
    private LinearLayout heroServices;
    private WatchlistItem heroItem;
    private final Runnable showHero = () -> renderHero(heroItem);

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        television = ExternalAppLauncher.isTelevision(this);
        if (television) {
            getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        }
        if (savedInstanceState != null) {
            section = savedInstanceState.getInt(STATE_SECTION);
            filter = savedInstanceState.getString(STATE_FILTER, filter);
            alphabetical = savedInstanceState.getBoolean(STATE_ALPHABETICAL);
            query = savedInstanceState.getString(STATE_QUERY, query);
        }

        installImageCache();
        apiClient = new WatchlistApiClient(WatchlistConfig.apiBaseUrl());
        imageLoader = new RemoteImageLoader();
        setContentView(createLayout());
        showSection(section);
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (items.isEmpty() || SystemClock.elapsedRealtime() - loadedAt > RELOAD_AFTER_MS) {
            load();
        }
    }

    @Override
    protected void onSaveInstanceState(Bundle state) {
        super.onSaveInstanceState(state);
        state.putInt(STATE_SECTION, section);
        state.putString(STATE_FILTER, filter);
        state.putBoolean(STATE_ALPHABETICAL, alphabetical);
        state.putString(STATE_QUERY, query);
    }

    @Override
    protected void onDestroy() {
        destroyed = true;
        mainHandler.removeCallbacksAndMessages(null);
        apiExecutor.shutdownNow();
        imageLoader.close();
        super.onDestroy();
    }

    @Override
    public void onBackPressed() {
        if (section == HOME) {
            super.onBackPressed();
        } else {
            showSection(HOME);
        }
    }

    private void installImageCache() {
        if (HttpResponseCache.getInstalled() == null) {
            try {
                HttpResponseCache.install(new File(getCacheDir(), "images"), 80L * 1024 * 1024);
            } catch (IOException ignored) {
                // Images then load from the network each time.
            }
        }
    }

    // Loading

    private void load() {
        if (loading) {
            return;
        }
        loading = true;
        failed = false;
        if (items.isEmpty()) {
            showSection(section);
        }
        inBackground(() -> {
            try {
                List<WatchlistItem> loaded = apiClient.getWatchlist();
                onMain(() -> {
                    loading = false;
                    loadedAt = SystemClock.elapsedRealtime();
                    show(loaded);
                    refreshAvailability();
                });
            } catch (Exception exception) {
                onMain(() -> {
                    loading = false;
                    failed = true;
                    if (items.isEmpty()) {
                        showSection(section);
                    }
                });
            }
        });
    }

    private void refreshAvailability() {
        if (availabilityRefreshed) {
            return;
        }
        availabilityRefreshed = true;
        inBackground(() -> {
            try {
                if (apiClient.refreshAvailability().ranPlexSync()) {
                    List<WatchlistItem> loaded = apiClient.getWatchlist();
                    onMain(() -> show(loaded));
                }
            } catch (Exception ignored) {
                // Cached data is already visible.
            }
        });
    }

    private void show(List<WatchlistItem> loaded) {
        boolean changed = !signature(loaded).equals(signature(items));
        items = loaded;
        if (!changed) {
            return;
        }
        if (updateGrid != null) {
            updateGrid.run();
        } else {
            showSection(section);
        }
    }

    private static List<String> signature(List<WatchlistItem> list) {
        List<String> signature = new ArrayList<>();
        for (WatchlistItem item : list) {
            signature.add(item.id() + item.title() + item.posterUrl() + Catalog.services(item));
        }
        return signature;
    }

    private void inBackground(Runnable work) {
        try {
            apiExecutor.execute(work);
        } catch (RejectedExecutionException ignored) {
            // The Activity is tearing down.
        }
    }

    private void onMain(Runnable work) {
        mainHandler.post(() -> {
            if (!destroyed) {
                work.run();
            }
        });
    }

    // Layout

    private View createLayout() {
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(television ? LinearLayout.HORIZONTAL : LinearLayout.VERTICAL);
        root.setBackgroundColor(Ui.BACKGROUND);
        content = new FrameLayout(this);
        navigation = createNavigation();
        if (television) {
            root.addView(navigation, new LinearLayout.LayoutParams(dp(TV_RAIL_DP), MATCH));
            root.addView(content, new LinearLayout.LayoutParams(0, MATCH, 1));
            return root;
        }

        root.addView(content, new LinearLayout.LayoutParams(MATCH, 0, 1));
        root.addView(navigation, new LinearLayout.LayoutParams(MATCH, WRAP));
        root.setSystemUiVisibility(View.SYSTEM_UI_FLAG_LAYOUT_STABLE | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN);
        root.setOnApplyWindowInsetsListener((view, insets) -> {
            topInset = insets.getSystemWindowInsetTop();
            root.setPadding(insets.getSystemWindowInsetLeft(), 0, insets.getSystemWindowInsetRight(), 0);
            // The stable inset leaves the keyboard out: the bar stays below it.
            navigation.setPadding(0, dp(6), 0, dp(6) + insets.getStableInsetBottom());
            content.setPadding(0, section == HOME && !items.isEmpty() ? 0 : topInset, 0, 0);
            return insets;
        });
        return root;
    }

    private LinearLayout createNavigation() {
        LinearLayout bar = new LinearLayout(this) {
            @Override
            public void addFocusables(ArrayList<View> views, int direction, int mode) {
                if (television && !hasFocus() && navigationItems[section] != null) {
                    // Entering the rail lands on the current screen, not on the nearest item.
                    views.add(navigationItems[section]);
                } else {
                    super.addFocusables(views, direction, mode);
                }
            }
        };
        bar.setOrientation(television ? LinearLayout.VERTICAL : LinearLayout.HORIZONTAL);
        bar.setGravity(Gravity.CENTER);
        bar.setBackgroundColor(Color.rgb(15, 20, 27));
        addNavigationItem(bar, HOME, R.drawable.ic_home, R.string.nav_home);
        addNavigationItem(bar, BROWSE, R.drawable.ic_browse, R.string.nav_browse);
        addNavigationItem(bar, SEARCH, R.drawable.ic_search, R.string.nav_search);
        return bar;
    }

    private void addNavigationItem(LinearLayout bar, int target, int icon, int label) {
        LinearLayout item = new LinearLayout(this);
        item.setId(View.generateViewId());
        item.setOrientation(LinearLayout.VERTICAL);
        item.setGravity(Gravity.CENTER);
        item.setFocusable(true);
        Ui.hideSystemFocusHighlight(item);
        item.setClickable(true);
        item.setPadding(0, dp(7), 0, dp(7));

        ImageView image = new ImageView(this);
        image.setImageResource(icon);
        item.addView(image, new LinearLayout.LayoutParams(dp(24), dp(24)));
        TextView text = Ui.singleLine(Ui.text(this, 12, Ui.TEXT_MUTED, true));
        text.setText(label);
        text.setGravity(Gravity.CENTER);
        text.setPadding(0, dp(3), 0, 0);
        item.addView(text);

        item.setOnClickListener(view -> showSection(target));
        item.setOnFocusChangeListener((view, focused) -> styleNavigation());
        LinearLayout.LayoutParams params = television
                ? new LinearLayout.LayoutParams(dp(TV_RAIL_DP - 12), WRAP)
                : new LinearLayout.LayoutParams(0, WRAP, 1);
        if (television) {
            params.setMargins(0, dp(8), 0, dp(8));
        }
        navigationItems[target] = item;
        bar.addView(item, params);
    }

    private void styleNavigation() {
        for (int index = 0; index < navigationItems.length; index++) {
            LinearLayout item = navigationItems[index];
            int color = item.isFocused() ? Ui.BACKGROUND : index == section ? Ui.ACCENT : Ui.TEXT_MUTED;
            ((ImageView) item.getChildAt(0)).setColorFilter(color);
            ((TextView) item.getChildAt(1)).setTextColor(color);
            item.setBackground(Ui.ripple(
                    this, Ui.rounded(this, item.isFocused() ? Color.WHITE : Color.TRANSPARENT, 12), 12));
        }
    }

    private void showSection(int target) {
        boolean navigationFocused = navigation.hasFocus();
        section = target;
        updateGrid = null;
        heroItem = null;
        mainHandler.removeCallbacks(showHero);
        imageLoader.forgetPending();
        content.removeAllViews();
        boolean overlapsStatusBar = target == HOME && !items.isEmpty();
        content.setPadding(0, television || overlapsStatusBar ? 0 : topInset, 0, 0);
        if (target != SEARCH) {
            hideKeyboard();
        }

        View view = items.isEmpty()
                ? createStatusView()
                : target == HOME ? createHome() : target == BROWSE ? createBrowse() : createSearch();
        content.addView(view, new FrameLayout.LayoutParams(MATCH, MATCH));
        styleNavigation();
        if (television && !navigationFocused) {
            view.requestFocus();
        }
    }

    private View createStatusView() {
        LinearLayout column = new LinearLayout(this);
        column.setOrientation(LinearLayout.VERTICAL);
        column.setGravity(Gravity.CENTER);
        column.setPadding(dp(32), 0, dp(32), 0);
        if (!failed) {
            column.addView(new ProgressBar(this));
        }
        TextView message = Ui.text(this, 17, Ui.TEXT, false);
        message.setGravity(Gravity.CENTER);
        message.setText(failed ? R.string.message_backend_error : R.string.message_loading);
        message.setPadding(0, dp(16), 0, dp(20));
        message.setMaxWidth(dp(420));
        column.addView(message);
        if (failed) {
            TextView retry = Ui.button(this, getString(R.string.action_retry), Ui.ACCENT, Ui.BACKGROUND);
            retry.setOnClickListener(view -> load());
            column.addView(retry);
        }
        return column;
    }

    // Home

    private View createHome() {
        LinearLayout rows = new LinearLayout(this);
        rows.setOrientation(LinearLayout.VERTICAL);
        rows.setClipChildren(false);
        rows.setPadding(0, 0, 0, dp(24));
        ScrollView scroll = new ScrollView(this);
        scroll.setVerticalScrollBarEnabled(false);
        scroll.setFocusable(false);
        scroll.addView(rows);

        WatchlistItem pick = Catalog.pickForDay(items, System.currentTimeMillis() / DAY_MS);
        if (!television && pick != null) {
            rows.addView(createHero());
            renderHero(pick);
        }
        addRow(scroll, rows, R.string.row_streaming, Catalog.FILTER_STREAMING);
        addRow(scroll, rows, R.string.row_recent, Catalog.FILTER_ALL);
        addRow(scroll, rows, R.string.row_plex, Catalog.PLEX);
        for (String service : List.of(Catalog.HBO, Catalog.PRIME, Catalog.SKYSHOWTIME, Catalog.CRUNCHYROLL)) {
            addRow(scroll, rows, 0, service);
        }
        addRow(scroll, rows, R.string.row_unavailable, Catalog.FILTER_UNAVAILABLE);
        addRow(scroll, rows, R.string.row_plex_only, Catalog.FILTER_PLEX_ONLY);
        if (!television) {
            return scroll;
        }

        // On TV the top of the screen describes the focused title.
        FrameLayout home = new FrameLayout(this);
        home.addView(createHero(), new FrameLayout.LayoutParams(MATCH, MATCH));
        FrameLayout.LayoutParams scrollParams = new FrameLayout.LayoutParams(MATCH, MATCH);
        scrollParams.topMargin = dp(TV_HERO_DP);
        home.addView(scroll, scrollParams);
        return home;
    }

    private View createHero() {
        FrameLayout hero = new FrameLayout(this);
        int width = getResources().getDisplayMetrics().widthPixels;
        int screenHeight = getResources().getDisplayMetrics().heightPixels;
        int height = television ? dp(330) : Math.min(width * 5 / 4, Math.min(dp(480), screenHeight * 7 / 10));

        heroBackdrop = new ImageView(this);
        heroBackdrop.setScaleType(ImageView.ScaleType.CENTER_CROP);
        FrameLayout.LayoutParams backdropParams = television
                ? new FrameLayout.LayoutParams(height * 16 / 9, height, Gravity.TOP | Gravity.END)
                : new FrameLayout.LayoutParams(MATCH, height);
        hero.addView(heroBackdrop, backdropParams);

        View fade = new View(this);
        fade.setBackground(Ui.fade(
                GradientDrawable.Orientation.TOP_BOTTOM,
                Ui.transparent(Ui.BACKGROUND, television ? 40 : 110),
                Ui.transparent(Ui.BACKGROUND, television ? 90 : 60),
                Ui.BACKGROUND));
        hero.addView(fade, new FrameLayout.LayoutParams(backdropParams));
        if (television) {
            View sideFade = new View(this);
            sideFade.setBackground(Ui.fade(
                    GradientDrawable.Orientation.LEFT_RIGHT,
                    Ui.BACKGROUND, Ui.transparent(Ui.BACKGROUND, 120), Color.TRANSPARENT));
            hero.addView(sideFade, new FrameLayout.LayoutParams(backdropParams));
        }

        LinearLayout info = new LinearLayout(this);
        info.setOrientation(LinearLayout.VERTICAL);
        if (!television) {
            TextView label = Ui.text(this, 13, Ui.ACCENT, true);
            label.setText(R.string.home_today);
            label.setPadding(0, 0, 0, dp(4));
            info.addView(label);
        }
        heroTitle = Ui.text(this, 30, Ui.TEXT, true);
        heroTitle.setMaxLines(television ? 1 : 2);
        heroTitle.setEllipsize(TextUtils.TruncateAt.END);
        info.addView(heroTitle);
        LinearLayout facts = new LinearLayout(this);
        facts.setGravity(Gravity.CENTER_VERTICAL);
        facts.setPadding(0, dp(8), 0, dp(10));
        heroMeta = Ui.text(this, 15, Ui.TEXT_MUTED, true);
        heroMeta.setPadding(0, 0, dp(12), 0);
        facts.addView(heroMeta);
        heroServices = new LinearLayout(this);
        facts.addView(heroServices);
        info.addView(facts);
        heroOverview = Ui.text(this, 15, Color.rgb(214, 222, 231), false);
        heroOverview.setLineSpacing(0, 1.12f);
        heroOverview.setMaxLines(television ? 4 : 3);
        heroOverview.setEllipsize(TextUtils.TruncateAt.END);
        info.addView(heroOverview);

        if (television) {
            FrameLayout.LayoutParams params = new FrameLayout.LayoutParams(dp(480), WRAP, Gravity.TOP | Gravity.START);
            params.setMargins(dp(28), dp(34), 0, 0);
            hero.addView(info, params);
            return hero;
        }

        TextView details = Ui.button(this, getString(R.string.action_details), Ui.ACCENT, Ui.BACKGROUND);
        details.setOnClickListener(view -> openDetails(heroItem));
        LinearLayout.LayoutParams buttonParams = new LinearLayout.LayoutParams(WRAP, dp(48));
        buttonParams.topMargin = dp(14);
        info.addView(details, buttonParams);
        info.setPadding(dp(16), 0, dp(16), dp(8));
        hero.addView(info, new FrameLayout.LayoutParams(MATCH, WRAP, Gravity.BOTTOM));
        hero.setLayoutParams(new LinearLayout.LayoutParams(MATCH, height));
        hero.setOnClickListener(view -> openDetails(heroItem));
        return hero;
    }

    private void renderHero(WatchlistItem item) {
        if (item == null || heroTitle == null) {
            return;
        }
        heroItem = item;
        heroTitle.setText(item.title());
        heroMeta.setText(item.year() == null ? "" : String.valueOf(item.year()));
        heroMeta.setVisibility(item.year() == null ? View.GONE : View.VISIBLE);
        heroOverview.setText(item.overview());
        Ui.showServices(heroServices, item);
        imageLoader.load(heroBackdrop, item.backdropUrl(), Math.min(1280, dp(television ? 586 : 400)), null);
    }

    /** Adds a poster row; empty rows are left out. A zero title uses the filter name. */
    private void addRow(ScrollView scroll, LinearLayout rows, int titleId, String rowFilter) {
        List<WatchlistItem> all = Catalog.filter(items, rowFilter, false);
        List<WatchlistItem> rowItems = new ArrayList<>();
        for (WatchlistItem item : all) {
            boolean plexOnly = Catalog.matches(item, Catalog.FILTER_PLEX_ONLY);
            if (rowItems.size() < ROW_LIMIT && (!plexOnly || Catalog.FILTER_PLEX_ONLY.equals(rowFilter))) {
                rowItems.add(item);
            }
        }
        if (rowItems.isEmpty()) {
            return;
        }

        int edge = dp(television ? 28 : 16);
        LinearLayout block = new LinearLayout(this);
        block.setOrientation(LinearLayout.VERTICAL);
        block.setClipChildren(false);
        TextView title = Ui.text(this, 18, Ui.TEXT, true);
        title.setText(titleId == 0 ? Ui.serviceName(this, rowFilter) : getString(titleId));
        title.setPadding(edge, dp(16), edge, dp(2));
        block.addView(title);

        LinearLayout cards = new LinearLayout(this);
        cards.setClipChildren(false);
        cards.setClipToPadding(false);
        cards.setPadding(edge, dp(10), edge, 0);
        HorizontalScrollView cardScroll = new HorizontalScrollView(this);
        cardScroll.setHorizontalScrollBarEnabled(false);
        cardScroll.setFocusable(false);
        cardScroll.addView(cards);
        block.addView(cardScroll);

        int cardWidth = dp(television ? 112 : 124);
        for (WatchlistItem item : rowItems) {
            PosterCard card = rowCard(cards, cardWidth);
            card.show(item, cardWidth);
            card.setOnClickListener(view -> openDetails(item));
            card.setOnFocusChangeListener((view, focused) -> {
                if (focused && television) {
                    heroItem = item;
                    mainHandler.removeCallbacks(showHero);
                    mainHandler.postDelayed(showHero, 180);
                    scroll.post(() -> scroll.smoothScrollTo(0, block.getTop()));
                }
            });
        }
        if (all.size() > rowItems.size()) {
            PosterCard more = rowCard(cards, cardWidth);
            more.showMore(getString(R.string.row_more));
            more.setOnClickListener(view -> {
                filter = rowFilter;
                showSection(BROWSE);
            });
        }
        rows.addView(block);
    }

    private PosterCard rowCard(LinearLayout cards, int width) {
        PosterCard card = new PosterCard(this, imageLoader);
        card.setId(View.generateViewId());
        card.setFocusable(true);
        card.setClickable(true);
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(width, WRAP);
        params.setMarginEnd(dp(12));
        cards.addView(card, params);
        return card;
    }

    // Browse

    private View createBrowse() {
        LinearLayout column = createColumn();
        int edge = dp(television ? 28 : 16);

        LinearLayout header = new LinearLayout(this);
        header.setGravity(Gravity.CENTER_VERTICAL);
        header.setPadding(edge, dp(television ? 24 : 12), edge, dp(8));
        LinearLayout titles = new LinearLayout(this);
        titles.setOrientation(LinearLayout.VERTICAL);
        TextView title = Ui.singleLine(Ui.text(this, 26, Ui.TEXT, true));
        titles.addView(title);
        TextView count = Ui.text(this, 14, Ui.TEXT_MUTED, false);
        titles.addView(count);
        header.addView(titles, new LinearLayout.LayoutParams(0, WRAP, 1));
        TextView sort = Ui.button(this, "", Ui.SURFACE_HIGH, Ui.TEXT);
        header.addView(sort, new LinearLayout.LayoutParams(WRAP, dp(44)));
        column.addView(header);

        LinearLayout chips = new LinearLayout(this);
        chips.setPadding(edge, dp(4), edge, dp(8));
        HorizontalScrollView chipScroll = new HorizontalScrollView(this);
        chipScroll.setHorizontalScrollBarEnabled(false);
        chipScroll.setFocusable(false);
        chipScroll.addView(chips);
        column.addView(chipScroll);

        FrameLayout gridFrame = new FrameLayout(this);
        GridView grid = createGrid(gridFrame);
        column.addView(gridFrame, new LinearLayout.LayoutParams(MATCH, 0, 1));

        updateGrid = () -> {
            List<WatchlistItem> shown = Catalog.filter(items, filter, alphabetical);
            title.setText(Ui.serviceName(this, filter));
            count.setText(getResources().getQuantityString(R.plurals.title_count, shown.size(), shown.size()));
            sort.setText(alphabetical ? R.string.sort_alphabetical : R.string.sort_date_added);
            for (int index = 0; index < chips.getChildCount(); index++) {
                TextView chip = (TextView) chips.getChildAt(index);
                boolean selected = filter.equals(chip.getTag());
                Ui.styleButton(chip, selected ? Ui.ACCENT : Ui.SURFACE_HIGH, selected ? Ui.BACKGROUND : Ui.TEXT);
            }
            showInGrid(shown, getString(R.string.message_empty));
        };
        sort.setOnClickListener(view -> {
            alphabetical = !alphabetical;
            updateGrid.run();
            grid.setSelection(0);
        });
        for (String option : Catalog.FILTERS) {
            if (Catalog.filter(items, option, false).isEmpty() && !option.equals(filter)) {
                continue;
            }
            TextView chip = Ui.button(this, Ui.serviceName(this, option), Ui.SURFACE_HIGH, Ui.TEXT);
            chip.setTag(option);
            chip.setTextSize(15);
            chip.setPadding(dp(16), 0, dp(16), 0);
            chip.setOnClickListener(view -> {
                filter = option;
                updateGrid.run();
                grid.setSelection(0);
            });
            LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(WRAP, dp(42));
            params.setMarginEnd(dp(8));
            chips.addView(chip, params);
        }
        updateGrid.run();
        return column;
    }

    // Search

    private View createSearch() {
        LinearLayout column = createColumn();
        int edge = dp(television ? 28 : 16);

        EditText input = new EditText(this);
        input.setId(View.generateViewId());
        input.setHint(R.string.search_hint);
        input.setHintTextColor(Ui.TEXT_MUTED);
        input.setTextColor(Ui.TEXT);
        input.setTextSize(18);
        input.setSingleLine(true);
        input.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS);
        input.setImeOptions(EditorInfo.IME_ACTION_SEARCH | EditorInfo.IME_FLAG_NO_EXTRACT_UI);
        input.setPadding(dp(18), 0, dp(18), 0);
        input.setCompoundDrawablesRelativeWithIntrinsicBounds(R.drawable.ic_search, 0, 0, 0);
        input.setCompoundDrawablePadding(dp(12));
        input.setOnFocusChangeListener((view, focused) -> {
            GradientDrawable background = Ui.rounded(this, Ui.SURFACE_HIGH, 26);
            background.setStroke(dp(2), focused ? Ui.ACCENT : Color.TRANSPARENT);
            input.setBackground(background);
        });
        input.setBackground(Ui.rounded(this, Ui.SURFACE_HIGH, 26));
        LinearLayout.LayoutParams inputParams = new LinearLayout.LayoutParams(MATCH, dp(52));
        inputParams.setMargins(edge, dp(television ? 26 : 14), edge, dp(6));
        column.addView(input, inputParams);

        TextView count = Ui.text(this, 14, Ui.TEXT_MUTED, false);
        count.setPadding(edge, dp(4), edge, dp(4));
        column.addView(count);
        FrameLayout gridFrame = new FrameLayout(this);
        GridView grid = createGrid(gridFrame);
        column.addView(gridFrame, new LinearLayout.LayoutParams(MATCH, 0, 1));

        updateGrid = () -> {
            List<WatchlistItem> found = Catalog.search(items, query);
            boolean blank = Catalog.normalize(query).isEmpty();
            count.setText(getResources().getQuantityString(R.plurals.title_count, found.size(), found.size()));
            count.setVisibility(found.isEmpty() ? View.INVISIBLE : View.VISIBLE);
            showInGrid(found, blank
                    ? getString(R.string.search_prompt)
                    : getString(R.string.search_no_results, query.trim()));
        };
        input.setText(query);
        input.setSelection(query.length());
        input.addTextChangedListener(new TextWatcher() {
            @Override
            public void beforeTextChanged(CharSequence text, int start, int count, int after) {
            }

            @Override
            public void onTextChanged(CharSequence text, int start, int before, int count) {
            }

            @Override
            public void afterTextChanged(Editable text) {
                query = text.toString();
                updateGrid.run();
            }
        });
        input.setOnEditorActionListener((view, action, event) -> {
            if (action != EditorInfo.IME_ACTION_SEARCH) {
                return false;
            }
            hideKeyboard();
            if (television && gridAdapter.getCount() > 0) {
                grid.requestFocus();
            }
            return true;
        });
        updateGrid.run();
        if (!television && query.isEmpty()) {
            input.requestFocus();
            input.post(() -> inputMethodManager().showSoftInput(input, 0));
        }
        return column;
    }

    // Grid

    private LinearLayout createColumn() {
        LinearLayout column = new LinearLayout(this);
        column.setOrientation(LinearLayout.VERTICAL);
        return column;
    }

    private GridView createGrid(FrameLayout frame) {
        int edgeDp = television ? 28 : 16;
        int gapDp = television ? 16 : 10;
        int usableDp = getResources().getConfiguration().screenWidthDp
                - (television ? TV_RAIL_DP : 0) - 2 * edgeDp;
        int columns = WatchlistConfig.gridColumns(usableDp + gapDp, (television ? 116 : 108) + gapDp);
        gridAdapter = new PosterAdapter(this, imageLoader, dp((usableDp - gapDp * (columns - 1)) / (float) columns));

        GridView grid = new GridView(this);
        grid.setId(View.generateViewId());
        grid.setNumColumns(columns);
        grid.setHorizontalSpacing(dp(gapDp));
        grid.setVerticalSpacing(dp(12));
        grid.setPadding(dp(edgeDp), dp(12), dp(edgeDp), dp(24));
        grid.setClipToPadding(false);
        grid.setVerticalScrollBarEnabled(false);
        Ui.hideSystemFocusHighlight(grid);
        grid.setSelector(new ColorDrawable(Color.TRANSPARENT));
        grid.setAdapter(gridAdapter);
        grid.setOnItemClickListener((parent, view, position, id) -> openDetails(gridAdapter.getItem(position)));
        grid.setOnFocusChangeListener((view, focused) -> {
            // GridView keeps its selected poster marked after focus leaves it.
            View selected = grid.getSelectedView();
            if (selected != null) {
                selected.setSelected(focused && !grid.isInTouchMode());
            }
        });
        grid.setOnScrollListener(new AbsListView.OnScrollListener() {
            @Override
            public void onScrollStateChanged(AbsListView view, int state) {
                if (state == SCROLL_STATE_TOUCH_SCROLL) {
                    hideKeyboard();
                }
            }

            @Override
            public void onScroll(AbsListView view, int first, int visible, int total) {
            }
        });
        frame.addView(grid, new FrameLayout.LayoutParams(MATCH, MATCH));

        gridMessage = Ui.text(this, 16, Ui.TEXT_MUTED, false);
        gridMessage.setGravity(Gravity.CENTER_HORIZONTAL);
        gridMessage.setPadding(dp(32), dp(56), dp(32), 0);
        frame.addView(gridMessage, new FrameLayout.LayoutParams(MATCH, WRAP));
        grid.setEmptyView(gridMessage);
        return grid;
    }

    private void showInGrid(List<WatchlistItem> shown, String emptyMessage) {
        gridMessage.setText(emptyMessage);
        gridAdapter.show(shown);
    }

    // Helpers

    private void openDetails(WatchlistItem item) {
        startActivity(new Intent(this, DetailsActivity.class).putExtra(DetailsActivity.EXTRA_ITEM, item));
    }

    private InputMethodManager inputMethodManager() {
        return (InputMethodManager) getSystemService(INPUT_METHOD_SERVICE);
    }

    private void hideKeyboard() {
        inputMethodManager().hideSoftInputFromWindow(content.getWindowToken(), 0);
    }

    private int dp(float value) {
        return Ui.dp(this, value);
    }
}
