package com.watchlist.tv;

import java.io.Serializable;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

/** Links that open one title on one owned streaming service. */
public final class StreamingLink implements Serializable {
    private static final long serialVersionUID = 1L;
    private final String providerName;
    private final String webUrl;
    private final String androidUrl;
    private final String androidTvUrl;

    public StreamingLink(String providerName, String webUrl, String androidUrl, String androidTvUrl) {
        this.providerName = providerName;
        this.webUrl = webUrl;
        this.androidUrl = androidUrl;
        this.androidTvUrl = androidTvUrl;
    }

    public String providerName() { return providerName; }
    public String webUrl() { return webUrl; }
    public String androidUrl() { return androidUrl; }
    public String androidTvUrl() { return androidTvUrl; }

    /** Links to try in order until an installed app accepts one. */
    public List<String> candidates(boolean television) {
        List<String> candidates = new ArrayList<>();
        if (television) {
            add(candidates, androidTvUrl);
        }
        add(candidates, androidUrl);
        add(candidates, webUrl);
        return Collections.unmodifiableList(candidates);
    }

    private static void add(List<String> candidates, String url) {
        if (url != null && !url.isEmpty() && !candidates.contains(url)) {
            candidates.add(url);
        }
    }
}
