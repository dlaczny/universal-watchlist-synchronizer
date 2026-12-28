package com.watchlist.tv;

import android.app.Activity;
import android.app.Dialog;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.HorizontalScrollView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import java.util.ArrayList;
import java.util.Collections;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.TreeSet;

/** Full-screen filters. Only the filters that the shown titles have data for appear. */
final class FilterDialog extends Dialog {
    private static final int MATCH = ViewGroup.LayoutParams.MATCH_PARENT;
    private static final int WRAP = ViewGroup.LayoutParams.WRAP_CONTENT;

    private final List<WatchlistItem> items;
    private final Filters filters;
    private final Runnable onChange;
    private final List<Runnable> chipStyles = new ArrayList<>();
    private final LinearLayout sections;
    private final TextView showButton;
    private final int edge;

    FilterDialog(Activity activity, boolean television, List<WatchlistItem> items, Filters filters, Runnable onChange) {
        super(activity, android.R.style.Theme_Black_NoTitleBar);
        this.items = items;
        this.filters = filters;
        this.onChange = onChange;
        edge = dp(television ? 48 : 16);

        LinearLayout root = column();
        root.setBackgroundColor(Ui.BACKGROUND);
        root.setFitsSystemWindows(true);
        TextView title = Ui.text(activity, 26, Ui.TEXT, true);
        title.setText(R.string.filters_title);
        title.setPadding(edge, dp(television ? 24 : 16), edge, dp(4));
        root.addView(title);

        sections = column();
        sections.setPadding(0, 0, 0, dp(16));
        ScrollView scroll = new ScrollView(activity);
        scroll.setVerticalScrollBarEnabled(false);
        scroll.setFocusable(false);
        scroll.addView(sections);
        root.addView(scroll, new LinearLayout.LayoutParams(MATCH, 0, 1));

        LinearLayout bar = new LinearLayout(activity);
        bar.setGravity(Gravity.CENTER_VERTICAL);
        bar.setPadding(edge, dp(12), edge, dp(television ? 24 : 12));
        showButton = Ui.button(activity, "", Ui.ACCENT, Ui.BACKGROUND);
        showButton.setOnClickListener(view -> dismiss());
        bar.addView(showButton, new LinearLayout.LayoutParams(television ? WRAP : 0, dp(50), television ? 0 : 1));
        TextView clear = Ui.button(activity, activity.getString(R.string.filters_clear), Ui.SURFACE_HIGH, Ui.TEXT);
        clear.setOnClickListener(view -> {
            filters.clear();
            changed();
        });
        LinearLayout.LayoutParams clearParams = new LinearLayout.LayoutParams(WRAP, dp(50));
        clearParams.setMarginStart(dp(12));
        bar.addView(clear, clearParams);
        root.addView(bar);

        addSections(activity);
        changed();
        setContentView(root, new ViewGroup.LayoutParams(MATCH, MATCH));
    }

    private void addSections(Activity activity) {
        Map<Filters.Sort, String> orders = new LinkedHashMap<>();
        orders.put(Filters.Sort.NEWEST, activity.getString(R.string.sort_date_added));
        orders.put(Filters.Sort.TITLE, activity.getString(R.string.sort_alphabetical));
        orders.put(Filters.Sort.YEAR, activity.getString(R.string.sort_year));
        orders.put(Filters.Sort.RATING, activity.getString(R.string.sort_rating));
        orders.put(Filters.Sort.SHORTEST, activity.getString(R.string.sort_shortest));
        addChoice(R.string.filters_sort, orders, () -> filters.sort, value -> {
            if (value != null) {
                filters.sort = value;
            }
        });

        Map<String, Integer> genreCounts = new HashMap<>();
        Map<String, Integer> languageCounts = new HashMap<>();
        TreeSet<Integer> decades = new TreeSet<>(Collections.reverseOrder());
        boolean runtimes = false;
        boolean watched = false;
        boolean tomatoes = false;
        boolean metacritic = false;
        boolean letterboxd = false;
        boolean imdb = false;
        for (WatchlistItem item : items) {
            TitleFacts facts = item.facts();
            for (String genre : facts.genres) {
                count(genreCounts, genre);
            }
            if (facts.language != null) {
                count(languageCounts, facts.language);
            }
            if (item.year() != null) {
                decades.add(Filters.decadeOf(item.year()));
            }
            runtimes |= facts.runtimeMinutes != null;
            watched |= Boolean.TRUE.equals(facts.watched);
            tomatoes |= facts.rottenTomatoes != null;
            metacritic |= facts.metacritic != null;
            letterboxd |= facts.letterboxd != null;
            imdb |= facts.imdb != null;
        }

        LinearLayout genres = addSection(R.string.filters_genre, !genreCounts.isEmpty());
        for (String genre : byCount(genreCounts)) {
            addChip(genres, Ui.genreName(activity, genre), () -> filters.genres.contains(genre), () -> {
                if (!filters.genres.remove(genre)) {
                    filters.genres.add(genre);
                }
            });
        }

        Map<Integer, String> decadeNames = new LinkedHashMap<>();
        for (Integer decade : decades) {
            decadeNames.put(decade, decade + "\u2013" + (decade + 9));
        }
        addChoice(R.string.filters_year, decadeNames, () -> filters.decade, value -> filters.decade = value);

        Map<Integer, String> runtimeNames = new LinkedHashMap<>();
        if (runtimes) {
            runtimeNames.put(0, activity.getString(R.string.runtime_up_to, 90));
            runtimeNames.put(1, activity.getString(R.string.runtime_between, 91, 120));
            runtimeNames.put(2, activity.getString(R.string.runtime_between, 121, 150));
            runtimeNames.put(3, activity.getString(R.string.runtime_over, 150));
        }
        addChoice(R.string.filters_runtime, runtimeNames, () -> filters.runtime, value -> filters.runtime = value);

        addRating("Rotten Tomatoes", tomatoes, "%.0f%%", new double[] {60, 75, 90},
                () -> filters.rottenTomatoes, value -> filters.rottenTomatoes = value);
        addRating("IMDb", imdb, "%.1f", new double[] {6, 7, 8},
                () -> filters.imdb, value -> filters.imdb = value);
        addRating("Metacritic", metacritic, "%.0f", new double[] {60, 70, 80},
                () -> filters.metacritic, value -> filters.metacritic = value);
        addRating("Letterboxd", letterboxd, "%.1f", new double[] {3, 3.5, 4},
                () -> filters.letterboxd, value -> filters.letterboxd = value);

        Map<String, String> languages = new LinkedHashMap<>();
        for (String language : byCount(languageCounts)) {
            languages.put(language, new Locale(language).getDisplayLanguage());
        }
        addChoice(R.string.filters_language, languages, () -> filters.language, value -> filters.language = value);

        LinearLayout other = addSection(R.string.filters_other, watched);
        if (watched) {
            addChip(other, activity.getString(R.string.filters_unwatched), () -> filters.unwatched,
                    () -> filters.unwatched = !filters.unwatched);
        }
    }

    private void addRating(
            String source, boolean known, String format, double[] minimums, Getter<Double> get, Setter<Double> set) {
        LinearLayout chips = addSection(getContext().getString(R.string.filters_rating, source), known);
        for (double minimum : minimums) {
            addOption(chips, getContext().getString(
                    R.string.rating_from, String.format(Locale.getDefault(), format, minimum)), minimum, get, set);
        }
    }

    private <T> void addChoice(int title, Map<T, String> options, Getter<T> get, Setter<T> set) {
        LinearLayout chips = addSection(title, !options.isEmpty());
        for (Map.Entry<T, String> option : options.entrySet()) {
            addOption(chips, option.getValue(), option.getKey(), get, set);
        }
    }

    /** One of several options; choosing it again clears the choice. */
    private <T> void addOption(LinearLayout chips, String label, T value, Getter<T> get, Setter<T> set) {
        addChip(chips, label, () -> value.equals(get.get()),
                () -> set.set(value.equals(get.get()) ? null : value));
    }

    private LinearLayout addSection(int title, boolean visible) {
        return addSection(getContext().getString(title), visible);
    }

    private LinearLayout addSection(String title, boolean visible) {
        LinearLayout chips = new LinearLayout(getContext());
        if (!visible) {
            return chips;
        }
        TextView heading = Ui.text(getContext(), 15, Ui.TEXT_MUTED, true);
        heading.setText(title);
        heading.setPadding(edge, dp(16), edge, dp(8));
        sections.addView(heading);
        chips.setPadding(edge, 0, edge, 0);
        HorizontalScrollView scroll = new HorizontalScrollView(getContext());
        scroll.setHorizontalScrollBarEnabled(false);
        scroll.setFocusable(false);
        scroll.addView(chips);
        sections.addView(scroll);
        return chips;
    }

    private void addChip(LinearLayout chips, String label, Getter<Boolean> selected, Runnable toggle) {
        TextView chip = Ui.button(getContext(), label, Ui.SURFACE_HIGH, Ui.TEXT);
        chip.setTextSize(15);
        chip.setPadding(dp(16), 0, dp(16), 0);
        chip.setOnClickListener(view -> {
            toggle.run();
            changed();
        });
        chipStyles.add(() -> {
            boolean on = selected.get();
            chip.setSelected(on);
            Ui.styleButton(chip, on ? Ui.ACCENT : Ui.SURFACE_HIGH, on ? Ui.BACKGROUND : Ui.TEXT);
        });
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(WRAP, dp(42));
        params.setMarginEnd(dp(8));
        chips.addView(chip, params);
    }

    private void changed() {
        for (Runnable style : chipStyles) {
            style.run();
        }
        int shown = filters.apply(items).size();
        showButton.setText(getContext().getResources().getQuantityString(R.plurals.filters_show, shown, shown));
        onChange.run();
    }

    private static void count(Map<String, Integer> counts, String key) {
        Integer current = counts.get(key);
        counts.put(key, current == null ? 1 : current + 1);
    }

    private static List<String> byCount(Map<String, Integer> counts) {
        List<String> keys = new ArrayList<>(counts.keySet());
        Collections.sort(keys, (first, second) -> {
            int order = Integer.compare(counts.get(second), counts.get(first));
            return order == 0 ? first.compareTo(second) : order;
        });
        return keys;
    }

    private LinearLayout column() {
        LinearLayout column = new LinearLayout(getContext());
        column.setOrientation(LinearLayout.VERTICAL);
        return column;
    }

    private int dp(float value) {
        return Ui.dp(getContext(), value);
    }

    private interface Getter<T> {
        T get();
    }

    private interface Setter<T> {
        void set(T value);
    }
}
