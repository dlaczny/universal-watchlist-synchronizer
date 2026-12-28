package com.watchlist.tv;

import android.content.Context;
import android.view.View;
import android.view.ViewGroup;
import android.widget.BaseAdapter;
import java.util.List;

/** Reuses poster cards in a grid. */
final class PosterAdapter extends BaseAdapter {
    private final Context context;
    private final RemoteImageLoader imageLoader;
    private final int posterWidthPx;
    private List<WatchlistItem> items = List.of();

    PosterAdapter(Context context, RemoteImageLoader imageLoader, int posterWidthPx) {
        this.context = context;
        this.imageLoader = imageLoader;
        this.posterWidthPx = posterWidthPx;
    }

    void show(List<WatchlistItem> newItems) {
        items = newItems;
        notifyDataSetChanged();
    }

    @Override
    public int getCount() {
        return items.size();
    }

    @Override
    public WatchlistItem getItem(int position) {
        return items.get(position);
    }

    @Override
    public long getItemId(int position) {
        return position;
    }

    @Override
    public View getView(int position, View reusable, ViewGroup parent) {
        PosterCard card = reusable instanceof PosterCard
                ? (PosterCard) reusable
                : new PosterCard(context, imageLoader);
        card.show(items.get(position), posterWidthPx);
        return card;
    }
}
