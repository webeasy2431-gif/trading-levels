#!/usr/bin/env python3
"""QQQ volume pivots in Nasdaq-100 futures prices, for the NinjaTrader "PropSim ETF Pivots" indicator.

Runs every half hour in New York regular hours and after the close (GitHub Actions, see
.github/workflows/etf-pivots.yml) and writes etf/latest.json. Standard library only.

Why QQQ only: it is about 75% of the dollar volume of the Nasdaq-100 ETFs (1-month median to
8 Dec 2026: QQQ 75%, TQQQ 12%, SQQQ 6%, QQQM 3%, QLD, PSQ and QID about 1% each). The leveraged
and inverse funds reset every day, so their prices do not map to the index with a fixed ratio.

Data (Yahoo Finance chart API, checked to allow automated access, Nov 2026):
  * QQQ 1-minute bars, regular hours only (9:30 AM to 4 PM New York), the last 7 days.
  * QQQ daily bars: the official open and close.
  * NQ futures 1-minute bars for the next two quarterly contracts (NQZ26.CME, NQH27.CME, ...),
    to turn QQQ prices into futures prices for the contract on the chart. NQ rather than MNQ
    because it trades in more minutes; NQ and MNQ of one month trade within a tick or two.

Method:
  * Ratio: for every minute in which both QQQ and the contract traded, contract close / QQQ
    close. Its median over the latest session (today's, once 30 minutes have matched)
    converts the volume levels.
  * QQQ Close: the official close x the ratio in the session's last minute.
  * QQQ Open: the official open x the ratio of the two 9:30 opens.
  * Volume levels: each minute's volume is spread evenly over its high-to-low range in 1-cent
    steps and smoothed over +/-10 cents; the highest peaks at least 40 cents apart (about 16
    NQ points) are kept. The highest is the POC (point of control), the others are HVNs
    (high-volume nodes).
  * Bad volume: Yahoo's QQQ 1-minute data often has 15 to 25 minutes a day whose volume is
    the day's running total, not the minute's (28.6 million shares at 3:00 PM on 7 Dec, when
    a normal minute is about 60,000); the same request a few minutes later can come back
    clean. A minute over 10 times the median of its 20 neighbours that also holds at least a
    quarter of the day's volume so far, or is over 40 times that median, is treated as bad:
    its volume is left out, because its real volume is unknown, and the count is written to
    the file. As a check, a session whose remaining volume is over 110% of Yahoo's daily
    volume for QQQ gets no volume levels.

Every price comes from these feeds; a futures price is a QQQ price times the measured ratio.
"""

import datetime as dt
import json
import os
import statistics
import sys
import urllib.request
from zoneinfo import ZoneInfo

NY = ZoneInfo("America/New_York")
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "etf")
UA = {"User-Agent": "Mozilla/5.0 (compatible; trading-levels/1.0)"}
TICK = 0.25
MONTH_CODES = {3: "H", 6: "M", 9: "U", 12: "Z"}
DAYS = 7                 # 1-minute history fetched (Yahoo keeps about 30 days, at most 8 per request)
NODES_KEPT = 6           # volume levels written per profile; the indicator chooses how many to show
COMPOSITE_SESSIONS = 5
MIN_DEVELOPING = 30      # minutes of today's session before its levels and ratio are used
SMOOTH_CENTS = 10
SEPARATION_CENTS = 40


def get_json(url):
    req = urllib.request.Request(url, headers=UA)
    with urllib.request.urlopen(req, timeout=30) as r:
        return json.loads(r.read().decode("utf-8"))


def chart(symbol, query):
    d = get_json(f"https://query1.finance.yahoo.com/v8/finance/chart/{symbol}?{query}")
    c = d.get("chart") or {}
    if not c.get("result"):
        raise RuntimeError(f"{symbol}: no data ({c.get('error')})")
    return c["result"][0]


def bars_of(res):
    """{bar start (epoch seconds): (open, high, low, close, volume)}, rows with every price only."""
    q = res["indicators"]["quote"][0]
    out = {}
    for i, t in enumerate(res.get("timestamp") or []):
        o, h, l, c, v = (q[k][i] for k in ("open", "high", "low", "close", "volume"))
        if None in (o, h, l, c):
            continue
        out[t] = (o, h, l, c, v or 0)
    return out


def minute_bars(symbol, now, prepost):
    end = int(now.timestamp())
    res = chart(symbol, f"interval=1m&period1={end - DAYS * 86400}&period2={end}&includePrePost={'true' if prepost else 'false'}")
    return {t: b for t, b in bars_of(res).items() if t % 60 == 0}, res.get("meta") or {}


def third_friday(y, m):
    d = dt.date(y, m, 15)
    while d.weekday() != 4:
        d += dt.timedelta(days=1)
    return d


def contracts(now):
    """The next two quarterly NQ contracts still trading at `now`. An expiring contract stops
    trading at 9:30 AM New York on its third Friday; NinjaTrader moves charts to the next one
    8 days earlier (the Thursday of the week before), which decides the "front" contract for
    charts that do not name a month."""
    out = []
    y, m = now.year, now.month
    while len(out) < 2:
        if m in MONTH_CODES:
            last = third_friday(y, m)
            if now < dt.datetime.combine(last, dt.time(9, 30), NY):
                out.append({
                    "month": f"{y}-{m:02d}", "name": f"{m:02d}-{y % 100:02d}",
                    "yahoo": f"NQ{MONTH_CODES[m]}{y % 100:02d}.CME",
                    "lastDay": last.isoformat(), "ninjaRoll": (last - dt.timedelta(days=8)).isoformat(),
                })
        m += 1
        if m > 12:
            y, m = y + 1, 1
    front = 0 if now.date() < dt.date.fromisoformat(out[0]["ninjaRoll"]) else 1
    for i, c in enumerate(out):
        c["ntFront"] = i == front
    return out


def ny(t):
    return dt.datetime.fromtimestamp(t, NY)


def sessions_of(qbars):
    """QQQ regular-hours minutes grouped by New York date."""
    s = {}
    for t in sorted(qbars):
        d = ny(t)
        if dt.time(9, 30) <= d.time() <= dt.time(15, 59):
            s.setdefault(d.date(), []).append(t)
    return s


def clean_volume(minutes, qbars):
    """Each minute's volume, with the bad ones (the day's running total) set to 0. The first
    minute is never one: a running total there is its own volume."""
    vols = [qbars[t][4] for t in minutes]
    out, cum, bad = [], 0, 0
    for i, v in enumerate(vols):
        nb = vols[max(0, i - 10):i] + vols[i + 1:i + 11]
        med = statistics.median(nb) if nb else 0
        if cum > 0 and v > 10 * med and (v >= 0.25 * cum or v > 40 * med):
            out.append(0)
            bad += 1
        else:
            out.append(v)
            cum += v
    return out, bad


def profile(minutes, vols, qbars):
    """Volume at each price in cents, each minute's volume spread evenly over its range."""
    prof = {}
    for t, v in zip(minutes, vols):
        if v <= 0:
            continue
        lo, hi = round(qbars[t][2] * 100), round(qbars[t][1] * 100)
        share = v / (hi - lo + 1)
        for k in range(lo, hi + 1):
            prof[k] = prof.get(k, 0.0) + share
    return prof


def peaks(prof, n):
    """The n highest peaks of the smoothed profile, at least SEPARATION_CENTS apart:
    [(price in cents, share of the profile's volume within +/-SMOOTH_CENTS)]."""
    if not prof:
        return []
    lo, hi = min(prof), max(prof)
    w = SMOOTH_CENTS
    base = lo - 2 * w - 1                 # far enough out that the smoothed volume is 0 at both ends
    raw = [prof.get(k, 0.0) for k in range(base, hi + 2 * w + 2)]
    pre = [0.0]
    for v in raw:
        pre.append(pre[-1] + v)
    keys = list(range(lo - w - 1, hi + w + 2))
    s = {k: pre[k - base + w + 1] - pre[k - base - w] for k in keys}

    def same(a, b):
        return abs(a - b) <= 1e-9 * max(abs(a), abs(b), 1.0)

    # A peak is a run of equal values higher than both neighbours; its middle is the price.
    # (One large minute spread evenly over its range makes such a flat top.)
    tops, i = [], 1
    while i < len(keys) - 1:
        j = i
        while j + 1 < len(keys) - 1 and same(s[keys[j + 1]], s[keys[i]]):
            j += 1
        v = s[keys[i]]
        if v > 0 and v > s[keys[i - 1]] and not same(v, s[keys[i - 1]]) and v > s[keys[j + 1]] and not same(v, s[keys[j + 1]]):
            tops.append(min(max((keys[i] + keys[j]) // 2, lo), hi))
        i = j + 1
    tops.sort(key=lambda k: -s[k])
    total = sum(prof.values())
    out = []
    for k in tops:
        if all(abs(k - j) >= SEPARATION_CENTS for j, _ in out):
            out.append((k, s[k] / total))
        if len(out) == n:
            break
    return out


def ratio_series(minutes, qbars, fbars):
    return [(t, fbars[t][3] / qbars[t][3]) for t in minutes if t in fbars]


def close_ratio(minutes, qbars, fbars):
    """Ratio in the session's last minute (4 PM, or 1 PM on a half day); if the contract did
    not trade then, the latest minute within 10 minutes before it that both traded."""
    last = minutes[-1]
    for t in reversed(minutes):
        if last - t > 600:
            break
        if t in fbars:
            return fbars[t][3] / qbars[t][3], t
    return None, None


def open_ratio(minutes, qbars, fbars):
    """Ratio of the two 9:30 opens; if the contract has no 9:30 minute, the first minute up
    to 9:40 that both traded (closes)."""
    first = minutes[0]
    if ny(first).time() == dt.time(9, 30) and first in fbars:
        return fbars[first][0] / qbars[first][0], first
    for t in minutes:
        if t - first > 600:
            break
        if t in fbars:
            return fbars[t][3] / qbars[t][3], t
    return None, None


def to_tick(x):
    return round(round(x / TICK) * TICK, 2)


def iso(t):
    return ny(t).isoformat()


def main(now=None):
    now = now or dt.datetime.now(NY)
    qbars, qmeta = minute_bars("QQQ", now, prepost=False)
    daily = bars_of(chart("QQQ", "interval=1d&range=1mo"))
    official = {ny(t).date(): b for t, b in daily.items()}
    sess = sessions_of(qbars)
    if not sess:
        raise RuntimeError("no QQQ regular-hours minutes")

    # Today's session is over at 4 PM, or at Yahoo's regular-hours end on a half day.
    today = now.date()
    reg = (qmeta.get("currentTradingPeriod") or {}).get("regular") or {}
    over = now.time() >= dt.time(16, 0) or (
        reg.get("start") and ny(reg["start"]).date() == today and now.timestamp() >= reg.get("end", 1e12))
    # A session the 7-day window starts in the middle of is left out.
    start = ny(int(now.timestamp()) - DAYS * 86400)     # the same instant minute_bars starts from
    whole = [d for d in sorted(sess) if not (d == start.date() and start.time() > dt.time(9, 30))]
    done = [d for d in whole if d < today or over]
    developing = today if today in whole and not over else None
    if not done:
        raise RuntimeError("no finished QQQ session in the data")
    prev = done[-1]

    # Sessions: volume clean-up and the checks that go in the file.
    info, clean = {}, {}
    for d in whole:
        vols, bad = clean_volume(sess[d], qbars)
        o = official.get(d)
        used = sum(vols)
        ok = bool(o and o[4] and used <= 1.1 * o[4])
        clean[d] = vols if ok else None
        info[d] = {
            "date": d.isoformat(), "day": d.strftime("%a"), "finished": d in done,
            "minutes": len(sess[d]), "badVolumeMinutes": bad, "volumeUsed": int(used),
            "dailyVolume": int(o[4]) if o and o[4] else None,
            "volumeLevels": ok,
            "officialOpen": round(o[0], 2) if o else None,
            "officialClose": round(o[3], 2) if o and d in done else None,
        }
    developing_nodes = bool(developing) and len(sess[developing]) >= MIN_DEVELOPING

    # QQQ levels (prices in QQQ dollars); converted per contract below.
    levels = []
    pc = info[prev]["officialClose"]
    if pc:
        levels.append({"label": f"QQQ Close {info[prev]['day']}", "kind": "close", "group": "openclose", "session": prev.isoformat(), "qqq": pc})
    open_day = developing or prev
    po = info[open_day]["officialOpen"]
    if po:
        levels.append({"label": f"QQQ Open {info[open_day]['day']}", "kind": "open", "group": "openclose", "session": open_day.isoformat(), "qqq": po})

    def add_nodes(minutes, vols, group, name, session):
        if vols is None:
            return
        for rank, (k, share) in enumerate(peaks(profile(minutes, vols, qbars), NODES_KEPT), 1):
            kind = "poc" if rank == 1 else "hvn"
            levels.append({"label": f"QQQ {'POC' if rank == 1 else 'HVN'} {name}", "kind": kind, "group": group,
                           "session": session, "rank": rank, "share": round(share, 4), "qqq": round(k / 100, 2)})

    add_nodes(sess[prev], clean[prev], "previous", info[prev]["day"], prev.isoformat())
    if developing_nodes:
        add_nodes(sess[developing], clean[developing], "today", info[developing]["day"] + " so far", developing.isoformat())
    comp = done[-COMPOSITE_SESSIONS:]
    if len(comp) >= 3 and all(clean[d] is not None for d in comp):
        mins = [t for d in comp for t in sess[d]]
        vols = [v for d in comp for v in clean[d]]
        add_nodes(mins, vols, "composite", f"{len(comp)}d", f"{comp[0].isoformat()}/{comp[-1].isoformat()}")

    # Per contract: the ratio and every level in its prices.
    out_contracts = []
    for c in contracts(now):
        try:
            fbars, _ = minute_bars(c["yahoo"], now, prepost=True)
        except Exception as e:  # a contract Yahoo cannot serve is left out, and the file says so
            c["error"] = str(e)
            out_contracts.append(c)
            continue
        ratio_day, series = None, []
        for d in ([developing] if developing else []) + list(reversed(done)):
            series = ratio_series(sess[d], qbars, fbars)
            if len(series) >= MIN_DEVELOPING:
                ratio_day = d
                break
        if not ratio_day:
            c["error"] = "too few minutes in which both QQQ and this contract traded"
            out_contracts.append(c)
            continue
        rs = [r for _, r in series]
        c.update({"ratio": round(statistics.median(rs), 5), "ratioSession": ratio_day.isoformat(),
                  "ratioMinutes": len(rs), "ratioLow": round(min(rs), 5), "ratioHigh": round(max(rs), 5)})
        cr, ct = close_ratio(sess[prev], qbars, fbars)
        if ct:
            # The contract's last price at the end of that minute, to check the chart is on this contract.
            c["check"] = {"time": iso(ct + 60), "price": fbars[ct][3]}
        orr, ot = open_ratio(sess[open_day], qbars, fbars)
        c["closeRatio"] = {"ratio": round(cr, 5), "minute": iso(ct)} if cr else None
        c["openRatio"] = {"ratio": round(orr, 5), "minute": iso(ot)} if orr else None
        out_contracts.append(c)

    for lv in levels:
        prices = {}
        for c in out_contracts:
            if "ratio" not in c:
                continue
            r = c["ratio"]
            if lv["kind"] == "close" and c.get("closeRatio"):
                r = c["closeRatio"]["ratio"]
            elif lv["kind"] == "open" and c.get("openRatio"):
                r = c["openRatio"]["ratio"]
            prices[c["month"]] = to_tick(lv["qqq"] * r)
        lv["prices"] = prices

    data = {
        "generatedAt": dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "source": "Yahoo Finance: QQQ 1-minute and daily bars, NQ futures 1-minute bars",
        "method": ("Volume levels: QQQ 1-minute volume spread over each minute's range, smoothed +/-10 cents, "
                   "peaks 40 cents apart. Futures price = QQQ price x the median ratio of contract to QQQ closes "
                   "in the latest session; QQQ Close and Open use the ratio in that minute."),
        "previousSession": prev.isoformat(),
        "developingSession": developing.isoformat() if developing else None,
        "sessions": [info[d] for d in whole],
        "contracts": out_contracts,
        "levels": levels,
    }
    if not any("ratio" in c for c in out_contracts):
        raise RuntimeError("no contract could be converted: " + "; ".join(c.get("error", "") for c in out_contracts))
    os.makedirs(OUT, exist_ok=True)
    with open(os.path.join(OUT, "latest.json"), "w", encoding="utf-8") as f:
        json.dump(data, f, indent=1)
        f.write("\n")
    print(json.dumps({k: data[k] for k in ("generatedAt", "previousSession", "developingSession")}))
    for c in out_contracts:
        print(c["yahoo"], c.get("ratio"), c.get("ratioSession"), c.get("ratioMinutes"), c.get("error", ""))
    for d in whole:
        i = info[d]
        print(i["date"], "minutes", i["minutes"], "bad", i["badVolumeMinutes"], "used", i["volumeUsed"], "daily", i["dailyVolume"], "levels", i["volumeLevels"])
    for lv in levels:
        print(f"{lv['label']:<24} {lv['qqq']:>8.2f}  " + "  ".join(f"{m} {p:,.2f}" for m, p in lv["prices"].items()))
    return 0


if __name__ == "__main__":
    sys.exit(main())
