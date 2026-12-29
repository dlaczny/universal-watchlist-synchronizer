package com.watchlist.tv;

import java.io.Serializable;
import java.util.ArrayList;
import java.util.List;

/** Names of all services with a title, also those that the user does not have. */
final class MarketOffers implements Serializable {
    static final MarketOffers NONE = new MarketOffers(List.of(), List.of(), List.of());

    private static final long serialVersionUID = 1L;

    final List<String> subscription;
    final List<String> free;
    final List<String> rentOrBuy;

    MarketOffers(List<String> subscription, List<String> free, List<String> rentOrBuy) {
        this.subscription = new ArrayList<>(subscription);
        this.free = new ArrayList<>(free);
        this.rentOrBuy = new ArrayList<>(rentOrBuy);
    }
}
