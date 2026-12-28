package com.watchlist.tv;

import static org.junit.Assert.assertEquals;

import java.util.List;
import org.junit.Test;

public class StreamingLinkTest {
    private static final String TV = "intent://play.hbomax.com/1#Intent;scheme=https;end";

    @Test
    public void candidates_onTelevision_startWithTvLink() {
        StreamingLink link = new StreamingLink("HBO Max", "https://web", "https://android", TV);

        assertEquals(List.of(TV, "https://android", "https://web"), link.candidates(true));
    }

    @Test
    public void candidates_onPhone_skipTvLink() {
        StreamingLink link = new StreamingLink("HBO Max", "https://web", "https://android", TV);

        assertEquals(List.of("https://android", "https://web"), link.candidates(false));
    }

    @Test
    public void candidates_skipMissingAndDuplicateLinks() {
        StreamingLink link = new StreamingLink("SkyShowtime", "https://web", "https://web", null);

        assertEquals(List.of("https://web"), link.candidates(true));
    }
}
