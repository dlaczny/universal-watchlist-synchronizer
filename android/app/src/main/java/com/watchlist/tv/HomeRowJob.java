package com.watchlist.tv;

import android.annotation.TargetApi;
import android.app.job.JobInfo;
import android.app.job.JobParameters;
import android.app.job.JobScheduler;
import android.app.job.JobService;
import android.content.BroadcastReceiver;
import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.os.Build;

/** Keeps the home screen row current while the app is closed. */
@TargetApi(Build.VERSION_CODES.O)
public final class HomeRowJob extends JobService {
    private static final int JOB_ID = 1;
    private static final long PERIOD_MS = 30 * 60 * 1000;

    static void schedule(Context context) {
        if (!HomeRow.isSupported(context)) {
            return;
        }
        JobScheduler scheduler = (JobScheduler) context.getSystemService(JOB_SCHEDULER_SERVICE);
        if (scheduler.getPendingJob(JOB_ID) == null) {
            scheduler.schedule(new JobInfo.Builder(JOB_ID, new ComponentName(context, HomeRowJob.class))
                    .setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY)
                    .setPeriodic(PERIOD_MS)
                    .setPersisted(true)
                    .build());
        }
    }

    @Override
    public boolean onStartJob(JobParameters parameters) {
        new Thread(() -> {
            try {
                WatchlistApiClient client = new WatchlistApiClient(WatchlistConfig.apiBaseUrl());
                HomeRow.update(this, client, client.getWatchlist());
            } catch (Exception ignored) {
                // The row keeps its last state until the next run.
            }
            jobFinished(parameters, false);
        }).start();
        return true;
    }

    @Override
    public boolean onStopJob(JobParameters parameters) {
        return false;
    }

    /** Starts the updates right after installation, before the app is opened. */
    public static final class Starter extends BroadcastReceiver {
        @Override
        public void onReceive(Context context, Intent intent) {
            schedule(context);
        }
    }
}
