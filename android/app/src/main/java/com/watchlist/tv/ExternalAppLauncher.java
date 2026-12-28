package com.watchlist.tv;

import android.app.Activity;
import android.app.UiModeManager;
import android.content.ActivityNotFoundException;
import android.content.Context;
import android.content.Intent;
import android.content.res.Configuration;
import android.net.Uri;
import java.net.URISyntaxException;
import java.util.List;

/** Opens titles in other installed apps. */
final class ExternalAppLauncher {
    private static final String PLEX_PACKAGE = "com.plexapp.android";

    private ExternalAppLauncher() {
    }

    static boolean openStreamingLink(Activity activity, StreamingLink link) {
        for (String url : link.candidates(isTelevision(activity))) {
            Intent intent = parse(url);
            if (intent != null && start(activity, intent)) {
                return true;
            }
        }
        return false;
    }

    /** Whether the title would play in Plezy instead of opening in Plex. */
    static boolean playsInPlezy(Context context, WatchlistItemDetails details) {
        return details.canPlayInPlezy()
                && view(details.plezyUrl()).resolveActivity(context.getPackageManager()) != null;
    }

    /** Plays a library title in Plezy, or opens its page in Plex. */
    static boolean openLibraryItem(Activity activity, WatchlistItemDetails details) {
        if (playsInPlezy(activity, details) && start(activity, view(details.plezyUrl()))) {
            return true;
        }
        if (details.plexUrl() != null
                && start(activity, view(details.plexUrl()).setPackage(PLEX_PACKAGE))) {
            return true;
        }

        Intent plex = isTelevision(activity)
                ? activity.getPackageManager().getLeanbackLaunchIntentForPackage(PLEX_PACKAGE)
                : null;
        if (plex == null) {
            plex = activity.getPackageManager().getLaunchIntentForPackage(PLEX_PACKAGE);
        }
        return plex != null && start(activity, plex);
    }

    private static Intent view(String url) {
        return new Intent(Intent.ACTION_VIEW, Uri.parse(url));
    }

    static boolean isTelevision(Context context) {
        UiModeManager uiMode = (UiModeManager) context.getSystemService(Context.UI_MODE_SERVICE);
        return uiMode != null
                && uiMode.getCurrentModeType() == Configuration.UI_MODE_TYPE_TELEVISION;
    }

    private static Intent parse(String url) {
        if (url.startsWith("https://")) {
            return new Intent(Intent.ACTION_VIEW, Uri.parse(url));
        }
        if (!url.startsWith("intent://")) {
            return null;
        }

        try {
            Intent parsed = Intent.parseUri(url, Intent.URI_INTENT_SCHEME);
            // The URI comes from a third party: keep only what selects a public app screen.
            Intent intent = new Intent(Intent.ACTION_VIEW, parsed.getData());
            intent.setPackage(parsed.getPackage());
            return intent;
        } catch (URISyntaxException exception) {
            return null;
        }
    }

    private static boolean start(Activity activity, Intent intent) {
        try {
            intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            activity.startActivity(intent);
            return true;
        } catch (ActivityNotFoundException | SecurityException exception) {
            return false;
        }
    }
}
