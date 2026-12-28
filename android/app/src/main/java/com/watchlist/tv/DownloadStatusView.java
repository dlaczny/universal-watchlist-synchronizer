package com.watchlist.tv;

import android.content.Context;
import android.content.res.ColorStateList;
import android.view.View;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.TextView;

/** One line about a download, with a progress bar while it runs. */
final class DownloadStatusView extends LinearLayout {
    /** A longer estimate only says that few people share the file. */
    private static final int LONGEST_ESTIMATE_MINUTES = 24 * 60;

    private final TextView label;
    private final ProgressBar bar;

    DownloadStatusView(Context context, boolean television) {
        super(context);
        setOrientation(VERTICAL);
        setVisibility(GONE);
        label = Ui.text(context, television ? 18 : 16, Ui.TEXT, true);
        addView(label);
        bar = new ProgressBar(context, null, android.R.attr.progressBarStyleHorizontal);
        bar.setProgressTintList(ColorStateList.valueOf(Ui.ACCENT));
        bar.setIndeterminateTintList(ColorStateList.valueOf(Ui.ACCENT));
        bar.setProgressBackgroundTintList(ColorStateList.valueOf(Ui.TEXT_MUTED));
        LayoutParams params = new LayoutParams(
                television ? Ui.dp(context, 420) : LayoutParams.MATCH_PARENT, Ui.dp(context, 18));
        params.topMargin = Ui.dp(context, 6);
        addView(bar, params);
    }

    void show(DownloadStatus status) {
        setVisibility(status.isRequested() ? View.VISIBLE : View.GONE);
        label.setText(describe(status));
        bar.setVisibility(status.isActive() && !DownloadStatus.WAITING.equals(status.state) ? VISIBLE : GONE);
        bar.setIndeterminate(!DownloadStatus.DOWNLOADING.equals(status.state));
        bar.setProgress(status.progress);
    }

    private String describe(DownloadStatus status) {
        Context context = getContext();
        switch (status.state) {
            case DownloadStatus.SEARCHING:
                return context.getString(R.string.download_state_searching);
            case DownloadStatus.WAITING:
                return context.getString(R.string.download_state_waiting);
            case DownloadStatus.DOWNLOADING:
                if (status.stalled) {
                    return context.getString(R.string.download_state_stalled, status.progress);
                }
                if (status.minutesLeft != null && status.minutesLeft > LONGEST_ESTIMATE_MINUTES) {
                    return context.getString(R.string.download_state_slow, status.progress);
                }
                return status.minutesLeft == null
                        ? context.getString(R.string.download_state_progress, status.progress)
                        : context.getString(R.string.download_state_progress_time, status.progress,
                                WatchlistItemDetails.formatRuntime(Math.max(1, status.minutesLeft)));
            case DownloadStatus.IMPORTING:
                return context.getString(status.stalled
                        ? R.string.download_state_import_problem
                        : R.string.download_state_importing);
            case DownloadStatus.DOWNLOADED:
                return context.getString(R.string.download_state_done);
            default:
                return "";
        }
    }
}
