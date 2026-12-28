package com.watchlist.tv;

import android.content.Context;
import android.content.res.ColorStateList;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.Drawable;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.graphics.drawable.StateListDrawable;
import android.os.Build;
import android.text.TextUtils;
import android.view.Gravity;
import android.view.View;
import android.widget.LinearLayout;
import android.widget.TextView;
import java.util.List;

/** Shared colours, sizes, and small views. */
final class Ui {
    static final int BACKGROUND = Color.rgb(11, 15, 20);
    static final int SURFACE = Color.rgb(24, 31, 40);
    static final int SURFACE_HIGH = Color.rgb(37, 46, 58);
    static final int TEXT = Color.rgb(248, 250, 252);
    static final int TEXT_MUTED = Color.rgb(160, 173, 188);
    static final int ACCENT = Color.rgb(103, 232, 249);
    static final int ERROR = Color.rgb(252, 165, 165);

    private Ui() {
    }

    static int dp(Context context, float value) {
        return Math.round(value * context.getResources().getDisplayMetrics().density);
    }

    static TextView text(Context context, float size, int color, boolean bold) {
        TextView view = new TextView(context);
        view.setTextSize(size);
        view.setTextColor(color);
        if (bold) {
            view.setTypeface(Typeface.DEFAULT_BOLD);
        }
        return view;
    }

    static TextView singleLine(TextView view) {
        view.setMaxLines(1);
        view.setEllipsize(TextUtils.TruncateAt.END);
        return view;
    }

    static GradientDrawable rounded(Context context, int color, float radius) {
        GradientDrawable drawable = new GradientDrawable();
        drawable.setColor(color);
        drawable.setCornerRadius(dp(context, radius));
        return drawable;
    }

    /** Pill-shaped button; a white fill marks D-pad focus. */
    static TextView button(Context context, CharSequence label, int fill, int textColor) {
        TextView button = text(context, 16, textColor, true);
        button.setId(View.generateViewId());
        button.setText(label);
        button.setGravity(Gravity.CENTER);
        button.setMinHeight(dp(context, 48));
        button.setPadding(dp(context, 22), 0, dp(context, 22), 0);
        button.setFocusable(true);
        button.setClickable(true);
        hideSystemFocusHighlight(button);
        styleButton(button, fill, textColor);
        return button;
    }

    /** The app draws its own focus marker. */
    static void hideSystemFocusHighlight(View view) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            view.setDefaultFocusHighlightEnabled(false);
        }
    }

    static void styleButton(TextView button, int fill, int textColor) {
        Context context = button.getContext();
        StateListDrawable background = new StateListDrawable();
        background.addState(new int[] {android.R.attr.state_focused}, rounded(context, Color.WHITE, 24));
        background.addState(new int[0], rounded(context, fill, 24));
        button.setBackground(ripple(context, background, 24));
        button.setTextColor(new ColorStateList(
                new int[][] {{android.R.attr.state_focused}, {}},
                new int[] {BACKGROUND, textColor}));
    }

    static Drawable ripple(Context context, Drawable content, float radius) {
        return new RippleDrawable(
                ColorStateList.valueOf(Color.argb(60, 255, 255, 255)),
                content,
                rounded(context, Color.WHITE, radius));
    }

    static TextView serviceBadge(Context context, String service) {
        TextView badge = singleLine(text(context, 11, serviceTextColor(service), true));
        badge.setText(serviceName(context, service));
        badge.setPadding(dp(context, 7), dp(context, 2), dp(context, 7), dp(context, 3));
        badge.setBackground(rounded(context, serviceColor(service), 6));
        return badge;
    }

    /** Fills a row with a badge for each service, or with the reason why there is none. */
    static void showServices(LinearLayout row, WatchlistItem item) {
        row.removeAllViews();
        List<String> services = Catalog.services(item);
        for (String service : services) {
            LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(
                    LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT);
            params.setMarginEnd(dp(row.getContext(), 6));
            row.addView(serviceBadge(row.getContext(), service), params);
        }
        if (services.isEmpty()) {
            TextView status = text(row.getContext(), 14, TEXT_MUTED, false);
            status.setText(unavailableReason(item));
            row.addView(status);
        }
    }

    static int unavailableReason(WatchlistItem item) {
        return "unreleased".equals(item.availabilityStatus()) || item.vodReleaseKnown() && !item.releasedOnVod()
                ? R.string.status_not_released
                : R.string.status_unavailable;
    }

    static String serviceName(Context context, String service) {
        switch (service) {
            case Catalog.PLEX:
                return "Plex";
            case Catalog.HBO:
                return "HBO Max";
            case Catalog.PRIME:
                return "Prime Video";
            case Catalog.SKYSHOWTIME:
                return "SkyShowtime";
            case Catalog.CRUNCHYROLL:
                return "Crunchyroll";
            case Catalog.FILTER_ALL:
                return context.getString(R.string.filter_all);
            case Catalog.FILTER_STREAMING:
                return context.getString(R.string.filter_streaming);
            case Catalog.FILTER_PLEX_ONLY:
                return context.getString(R.string.filter_plex_only);
            case Catalog.FILTER_UNAVAILABLE:
                return context.getString(R.string.filter_unavailable);
            default:
                return service;
        }
    }

    static int serviceColor(String service) {
        switch (service) {
            case Catalog.PLEX:
                return Color.rgb(229, 160, 13);
            case Catalog.HBO:
                return Color.rgb(109, 58, 214);
            case Catalog.PRIME:
                return Color.rgb(12, 105, 190);
            case Catalog.SKYSHOWTIME:
                return Color.rgb(15, 118, 110);
            case Catalog.CRUNCHYROLL:
                return Color.rgb(244, 117, 33);
            default:
                return SURFACE_HIGH;
        }
    }

    static int serviceTextColor(String service) {
        return Catalog.PLEX.equals(service) || Catalog.CRUNCHYROLL.equals(service) ? BACKGROUND : TEXT;
    }

    static GradientDrawable fade(GradientDrawable.Orientation orientation, int... colors) {
        return new GradientDrawable(orientation, colors);
    }

    static int transparent(int color, int alpha) {
        return Color.argb(alpha, Color.red(color), Color.green(color), Color.blue(color));
    }
}
