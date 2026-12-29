package com.watchlist.tv;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

import java.util.List;
import org.json.JSONException;
import org.json.JSONObject;
import org.junit.Test;

public class VodSessionTest {
    private static final long MINUTE = 60 * 1000;
    private static final long STEP = 15 * 1000;

    @Test
    public void update_reportsOnceAtNinetyPercent() {
        VodSession session = session();
        assertEquals(0, play(session, 0, 39 * MINUTE, 45 * MINUTE));
        assertEquals(1, play(session, 39 * MINUTE, 45 * MINUTE, 45 * MINUTE));
        assertFalse(session.end());
    }

    @Test
    public void update_ignoresAJumpToTheEnd() {
        VodSession session = session();
        assertFalse(session.update(true, 0, 45 * MINUTE, 0));
        assertFalse(session.update(true, 44 * MINUTE, 45 * MINUTE, STEP));
        assertFalse(session.end());
    }

    @Test
    public void end_reportsATitleWithoutLength() {
        VodSession session = session();
        assertEquals(0, play(session, 0, 50 * MINUTE, -1));
        assertTrue(session.end());
        assertFalse(session.end());
    }

    @Test
    public void end_leavesOutATitleThatOnlyStarted() {
        VodSession session = session();
        play(session, 0, 5 * MINUTE, -1);
        assertFalse(session.end());
    }

    @Test
    public void update_doesNotCountPausesAndSleep() {
        VodSession session = session();
        session.update(true, 1000, 0, 0);
        session.update(false, 11_000, 0, 10_000);
        session.update(true, 11_000, 0, 5 * MINUTE);
        session.update(true, 12_000, 0, 60 * MINUTE);
        assertEquals(10_000, session.playedMs);
    }

    @Test
    public void toJson_leavesOutWhatTheAppDidNotSay() throws JSONException {
        VodSession session = new VodSession(new VodSession.Fields("", " ", null, "gti", null));
        session.update(true, 90_000, -1, 0);

        JSONObject json = VodOutbox.toJson("app", session, "id", "2026-12-29T18:00:00Z");

        assertFalse(json.has("title"));
        assertFalse(json.has("durationSeconds"));
        assertEquals("gti", json.getString("mediaId"));
        assertEquals(90, json.getInt("positionSeconds"));
    }

    @Test
    public void parse_describesMatches() throws JSONException {
        VodPlay play = VodPlay.parse("[{\"app\":\"com.wbd.stream\",\"reported\":\"Scion\",\"watchedAt\":\"2026-12-29T18:00:00+00:00\","
                + "\"status\":\"certain\",\"matches\":[{\"isSeries\":true,\"title\":\"The Rehearsal\",\"seasonNumber\":1,"
                + "\"episodeNumber\":2,\"episodeTitle\":\"Scion\"},{\"isSeries\":false,\"title\":\"Susza\"}]}]").get(0);

        assertEquals("HBO Max", play.serviceName());
        assertEquals(List.of("The Rehearsal S1E2 Scion", "Susza"), play.matches);
    }

    private static VodSession session() {
        return new VodSession(new VodSession.Fields("Title", null, null, null, null));
    }

    /** Returns how many times the title was reported. */
    private static int play(VodSession session, long from, long to, long duration) {
        int reports = 0;
        for (long position = from; position <= to; position += STEP) {
            reports += session.update(true, position, duration, position) ? 1 : 0;
        }
        return reports;
    }
}
