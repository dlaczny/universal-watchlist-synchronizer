package com.watchlist.tv;

import android.content.Context;
import android.graphics.Outline;
import android.graphics.drawable.GradientDrawable;
import android.view.Gravity;
import android.view.View;
import android.view.ViewOutlineProvider;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;
import java.util.List;

/** Poster with service badges and a title. Highlights itself when focused or selected. */
final class PosterCard extends LinearLayout {
    private static final float CORNER_DP = 10;

    private final RemoteImageLoader imageLoader;
    private final FrameLayout frame;
    private final ImageView artwork;
    private final TextView missingArtwork;
    private final LinearLayout badges;
    private final TextView episode;
    private final TextView title;
    private boolean highlighted;

    PosterCard(Context context, RemoteImageLoader imageLoader) {
        super(context);
        this.imageLoader = imageLoader;
        setOrientation(VERTICAL);
        setClipChildren(false);
        Ui.hideSystemFocusHighlight(this);

        frame = new FrameLayout(context) {
            @Override
            protected void onMeasure(int widthSpec, int heightSpec) {
                int height = MeasureSpec.getSize(widthSpec) * 3 / 2;
                super.onMeasure(widthSpec, MeasureSpec.makeMeasureSpec(height, MeasureSpec.EXACTLY));
            }
        };
        frame.setBackground(Ui.rounded(context, Ui.SURFACE, CORNER_DP));
        frame.setOutlineProvider(new ViewOutlineProvider() {
            @Override
            public void getOutline(View view, Outline outline) {
                outline.setRoundRect(0, 0, view.getWidth(), view.getHeight(), Ui.dp(context, CORNER_DP));
            }
        });
        frame.setClipToOutline(true);
        addView(frame, new LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT));

        missingArtwork = Ui.text(context, 15, Ui.TEXT_MUTED, true);
        missingArtwork.setGravity(Gravity.CENTER);
        missingArtwork.setPadding(Ui.dp(context, 8), 0, Ui.dp(context, 8), 0);
        frame.addView(missingArtwork, match());

        artwork = new ImageView(context);
        artwork.setScaleType(ImageView.ScaleType.CENTER_CROP);
        frame.addView(artwork, match());

        badges = new LinearLayout(context);
        badges.setOrientation(VERTICAL);
        FrameLayout.LayoutParams badgeParams = new FrameLayout.LayoutParams(
                LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT, Gravity.BOTTOM | Gravity.START);
        int inset = Ui.dp(context, 6);
        badgeParams.setMargins(inset, inset, inset, inset);
        frame.addView(badges, badgeParams);

        episode = Ui.singleLine(Ui.text(context, 12, Ui.TEXT, true));
        episode.setPadding(inset, Ui.dp(context, 2), inset, Ui.dp(context, 3));
        episode.setBackground(Ui.rounded(context, Ui.transparent(Ui.BACKGROUND, 215), 6));
        episode.setVisibility(GONE);
        FrameLayout.LayoutParams episodeParams = new FrameLayout.LayoutParams(
                LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT, Gravity.TOP | Gravity.END);
        episodeParams.setMargins(inset, inset, inset, inset);
        frame.addView(episode, episodeParams);

        title = Ui.singleLine(Ui.text(context, 13, Ui.TEXT_MUTED, false));
        title.setPadding(Ui.dp(context, 2), Ui.dp(context, 7), 0, Ui.dp(context, 4));
        addView(title);
    }

    void show(WatchlistItem item, int widthPx) {
        title.setText(item.title());
        setContentDescription(item.title());
        missingArtwork.setText(item.title());
        imageLoader.load(artwork, item.posterUrl(), widthPx, null);

        SeriesInfo.Episode next = item.series() == null ? null : item.series().next;
        showEpisode(next == null ? "" : next.code());

        badges.removeAllViews();
        List<String> services = Catalog.services(item);
        for (String service : services.subList(0, Math.min(3, services.size()))) {
            LayoutParams params = new LayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT);
            params.topMargin = Ui.dp(getContext(), 4);
            badges.addView(Ui.serviceBadge(getContext(), service), params);
        }
    }

    /** Short text in the corner of the poster, such as S2E4. */
    void showEpisode(String text) {
        episode.setText(text);
        episode.setVisibility(text.isEmpty() ? GONE : VISIBLE);
    }

    /** Turns the card into a link to the full list. */
    void showMore(String label) {
        title.setText("");
        setContentDescription(label);
        missingArtwork.setText(label);
        missingArtwork.setTextColor(Ui.TEXT);
    }

    @Override
    protected void drawableStateChanged() {
        super.drawableStateChanged();
        boolean highlight = isFocused() || isSelected();
        if (frame == null || highlight == highlighted) {
            return;
        }
        highlighted = highlight;
        GradientDrawable ring = null;
        if (highlight) {
            ring = new GradientDrawable();
            ring.setCornerRadius(Ui.dp(getContext(), CORNER_DP));
            ring.setStroke(Ui.dp(getContext(), 3), Ui.TEXT);
        }
        frame.setForeground(ring);
        title.setTextColor(highlight ? Ui.TEXT : Ui.TEXT_MUTED);
        animate().scaleX(highlight ? 1.06f : 1f).scaleY(highlight ? 1.06f : 1f).setDuration(120).start();
    }

    private static FrameLayout.LayoutParams match() {
        return new FrameLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT);
    }
}
