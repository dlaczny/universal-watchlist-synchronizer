package com.watchlist.tv;

import android.app.AlertDialog;
import android.content.Context;

/** Asks before files are put on the "To be deleted" shelf. */
final class RemovalDialog {
    private RemovalDialog() {
    }

    static void show(Context context, String title, Runnable confirmed) {
        new AlertDialog.Builder(context, android.R.style.Theme_DeviceDefault_Dialog_Alert)
                .setTitle(context.getString(R.string.removal_question, title))
                .setMessage(R.string.removal_explanation)
                .setPositiveButton(R.string.removal_ok, (dialog, which) -> confirmed.run())
                .setNegativeButton(R.string.removal_cancel, null)
                .show();
    }

    /** What the server answered to the request. */
    static int message(String status) {
        switch (status) {
            case "scheduled":
                return R.string.removal_scheduled;
            case "no_files":
                return R.string.removal_no_files;
            default:
                return R.string.cleanup_failed;
        }
    }
}
