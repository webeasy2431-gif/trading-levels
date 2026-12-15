#!/usr/bin/env python3
"""Daily MNQ levels and news times for the NinjaTrader "PropSim Levels" indicator.

Runs after the CME close (GitHub Actions, see .github/workflows/daily-levels.yml)
and writes daily/latest.json plus a dated copy. Standard library only.

Data (both checked to allow automated access, Nov 2026):
  * Yahoo Finance chart API: CME Micro E-mini Nasdaq-100 futures (MNQ), daily bars of
    the contract month NinjaTrader charts use (it rolls 8 days before the third-Friday
    expiry, e.g. into 03-27 on 10 Dec 2026). Bars before that rollover date come from
    the previous contract, moved by NinjaTrader's offset (the new contract's close
    minus the old one's on the trading day before the rollover date), the way a chart
    with NinjaTrader's "Merge back adjusted" policy shows them. Yahoo's continuous MNQ=F
    rolls on its own schedule, so it is only a fallback. Yahoo's daily close for futures
    is the exchange settlement price.
  * ForexFactory weekly calendar feed (nfs.faireconomy.media): event times,
    impact, forecast and previous values.
Not used: CME's website (its terms prohibit scraping) and CBOE (blocks scripts),
so options-based "hedge pressure" levels are entered by hand in the indicator.

Every number comes from these feeds; nothing is estimated except the risk
interval estimate, which is labelled as such.
"""

import csv
import datetime as dt
import json
import math
import os
import statistics
import sys
import urllib.request
from zoneinfo import ZoneInfo

NY = ZoneInfo("America/New_York")
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "daily")
UA = {"User-Agent": "Mozilla/5.0 (compatible; trading-levels/1.0)"}


def get_json(url):
    req = urllib.request.Request(url, headers=UA)
    with urllib.request.urlopen(req, timeout=30) as r:
        return json.loads(r.read().decode("utf-8"))


def daily_bars(symbol="MNQ=F", rng="6mo"):
    """Daily bars dated by their trading day. Yahoo stamps finished futures bars at midnight
    New York, but the bar still forming carries a time from the session in progress
    (Sunday evening, for example), so the stamp `ts` is kept to tell the two apart."""
    d = get_json(f"https://query1.finance.yahoo.com/v8/finance/chart/{symbol}?range={rng}&interval=1d")
    res = d["chart"]["result"][0]
    q = res["indicators"]["quote"][0]
    bars = []
    for t, o, h, l, c in zip(res["timestamp"], q["open"], q["high"], q["low"], q["close"]):
        if None in (o, h, l, c):
            continue
        bars.append({"ts": t, "date": dt.datetime.fromtimestamp(t, NY).date(), "o": o, "h": h, "l": l, "c": c})
    return bars


MONTH_CODES = {3: "H", 6: "M", 9: "U", 12: "Z"}


def third_friday(y, m):
    d = dt.date(y, m, 15)
    while d.weekday() != 4:
        d += dt.timedelta(days=1)
    return d


def contract(y, m):
    """A quarterly contract: name as NinjaTrader shows it, Yahoo symbol, and NinjaTrader's
    rollover date out of it (8 days before the third-Friday expiry)."""
    return {"y": y, "m": m, "name": f"{m:02d}-{y % 100:02d}", "yahoo": f"MNQ{MONTH_CODES[m]}{y % 100:02d}.CME",
            "rollOut": third_friday(y, m) - dt.timedelta(days=8)}


def ninja_front(session_day):
    """The contract NinjaTrader's charts use for `session_day`, and the one before it."""
    y, m = session_day.year, ((session_day.month - 1) // 3) * 3 + 3
    c = contract(y, m)
    if session_day >= c["rollOut"]:
        y, m = (y + 1, 3) if m == 12 else (y, m + 3)
        c = contract(y, m)
    py, pm = (c["y"] - 1, 12) if c["m"] == 3 else (c["y"], c["m"] - 3)
    return c, contract(py, pm)


def merged_bars(session_day):
    """Daily bars as a NinjaTrader chart of the current contract shows them with the
    "Merge back adjusted" policy: the current contract from the rollover date, and the
    previous contract before it, moved by the rollover offset."""
    cur, prev = ninja_front(session_day)
    roll = prev["rollOut"]
    new = daily_bars(cur["yahoo"])
    old, old_src = None, prev["yahoo"]
    try:
        old = daily_bars(prev["yahoo"])
    except Exception as e:  # Yahoo drops expired contracts; its continuous MNQ=F still has the old bars
        print(f"{prev['yahoo']} failed ({e}); using MNQ=F for the bars before {roll}")
    if not old or not any(b["date"] < roll for b in old):
        old, old_src = daily_bars("MNQ=F"), "MNQ=F"
    old = [b for b in old if b["date"] < roll]
    newer = [b for b in new if b["date"] >= roll]
    # Offset: the two contracts' closes on the last trading day before the rollover date.
    closes_new = {b["date"]: b["c"] for b in new if b["date"] < roll}
    common = sorted(set(closes_new) & {b["date"] for b in old})
    if not common:
        raise SystemExit(f"no trading day before {roll} with both {old_src} and {cur['yahoo']}; not writing levels")
    day = common[-1]
    offset = closes_new[day] - [b["c"] for b in old if b["date"] == day][-1]
    shifted = [dict(b, o=b["o"] + offset, h=b["h"] + offset, l=b["l"] + offset, c=b["c"] + offset) for b in old]
    info = {"name": cur["name"], "yahoo": cur["yahoo"], "rolledFrom": prev["name"], "rolloverDate": roll.isoformat(),
            "offset": round(offset, 2), "offsetDay": day.isoformat(), "olderBarsFrom": old_src}
    return shifted + newer, info


def next_trading_day(now):
    """The CME trading day that starts at 6 PM New York after `now` (or is in progress)."""
    d = now.date()
    if now.hour >= 17:              # after the 5 PM close the next session belongs to tomorrow
        d += dt.timedelta(days=1)
    while d.weekday() >= 5:         # Saturday / Sunday sessions belong to Monday
        d += dt.timedelta(days=1)
    return d


def fmt_day(d):
    return d.strftime("%a %d %b")


def session_start(session_day):
    """6 PM New York on the evening before the trading day (Sunday evening for Monday)."""
    return dt.datetime.combine(session_day - dt.timedelta(days=1), dt.time(18, 0), NY)


def finished_bars(bars, session_day):
    """Bars of trading days that ended before `session_day` began. A bar stamped at or after
    the 6 PM start is the current session still forming, whatever date the stamp shows."""
    start = session_start(session_day).timestamp()
    done, seen = [], set()
    for b in bars:
        if b["date"] >= session_day or b["ts"] >= start or b["date"] in seen:
            continue
        seen.add(b["date"])
        done.append(b)
    return done


def levels_from(bars, session_day):
    done = finished_bars(bars, session_day)
    if len(done) < 25:
        raise SystemExit("not enough daily history")
    pd_ = done[-1]
    if pd_["date"].weekday() >= 5:
        raise SystemExit(f"previous trading day came out as {fmt_day(pd_['date'])}, a weekend; not writing levels")
    out = [
        {"price": pd_["h"], "label": "PD High", "kind": "resistance", "why": f"Previous trading day's high ({fmt_day(pd_['date'])})."},
        {"price": pd_["l"], "label": "PD Low", "kind": "support", "why": f"Previous trading day's low ({fmt_day(pd_['date'])})."},
        {"price": pd_["c"], "label": "PD Close", "kind": "reference", "why": f"Previous trading day's settlement price, Yahoo's daily close ({fmt_day(pd_['date'])}). A chart's last trade at 5 PM can differ."},
    ]
    # Previous full week (Mon-Fri) and the week so far.
    week_start = session_day - dt.timedelta(days=session_day.weekday())
    prev_week = [b for b in done if week_start - dt.timedelta(days=7) <= b["date"] < week_start]
    this_week = [b for b in done if b["date"] >= week_start]
    if prev_week:
        out.append({"price": max(b["h"] for b in prev_week), "label": "Prev Week High", "kind": "resistance", "why": f"High of the week of {fmt_day(prev_week[0]['date'])}."})
        out.append({"price": min(b["l"] for b in prev_week), "label": "Prev Week Low", "kind": "support", "why": f"Low of the week of {fmt_day(prev_week[0]['date'])}."})
    if this_week:
        out.append({"price": max(b["h"] for b in this_week), "label": "Week High", "kind": "resistance", "why": "High of this week so far."})
        out.append({"price": min(b["l"] for b in this_week), "label": "Week Low", "kind": "support", "why": "Low of this week so far."})
    # Previous calendar month.
    first = session_day.replace(day=1)
    pm_end = first - dt.timedelta(days=1)
    prev_month = [b for b in done if b["date"].year == pm_end.year and b["date"].month == pm_end.month]
    if prev_month:
        out.append({"price": max(b["h"] for b in prev_month), "label": "Prev Month High", "kind": "resistance", "why": f"High of {pm_end.strftime('%B %Y')}."})
        out.append({"price": min(b["l"] for b in prev_month), "label": "Prev Month Low", "kind": "support", "why": f"Low of {pm_end.strftime('%B %Y')}."})
    for lv in out:
        lv["price"] = round(lv["price"] * 4) / 4           # NQ / MNQ tick 0.25
    return done, out


def atr(done, n=14):
    trs = []
    for prev, b in zip(done[-n - 1:-1], done[-n:]):
        trs.append(max(b["h"] - b["l"], abs(b["h"] - prev["c"]), abs(b["l"] - prev["c"])))
    return sum(trs) / len(trs)


def vol_metric(done, upto=None, n=20):
    """Price x standard deviation of the last n daily log returns, as of `upto` (inclusive)."""
    rows = [b for b in done if upto is None or b["date"] <= upto]
    closes = [b["c"] for b in rows[-n - 1:]]
    rets = [math.log(b / a) for a, b in zip(closes, closes[1:])]
    return closes[-1] * statistics.stdev(rets)


def ri_estimate(done):
    """Risk interval estimate, calibrated to the trader's values in ri_history.csv when available."""
    path = os.path.join(ROOT, "ri_history.csv")
    hist = []
    if os.path.exists(path):
        with open(path, newline="") as f:
            for row in csv.DictReader(f):
                if row.get("product") == "NQ":
                    hist.append((dt.date.fromisoformat(row["date"]), float(row["ri"])))
    metric = vol_metric(done)
    ratios = []
    for d, ri in hist:
        try:
            ratios.append(ri / vol_metric(done, upto=d))
        except (statistics.StatisticsError, ZeroDivisionError, IndexError):
            pass
    factor = statistics.median(ratios) if ratios else 1.0
    last = hist[-1] if hist else None
    return {
        "product": "NQ / MNQ",
        "manual": last[1] if last else None,
        "manualDate": last[0].isoformat() if last else None,
        "estimate": round(metric * factor * 4) / 4,
        "method": "price x stdev(20 daily log returns) x calibration factor",
        "factor": round(factor, 4),
        "calibratedOn": len(ratios),
        "note": "Estimate, not the trader's number. The manual value is the last one the trader showed.",
    }


def events(session_day):
    """High / medium impact releases from the trading-day start (6 PM) to the end of the week."""
    feeds = ["https://nfs.faireconomy.media/ff_calendar_thisweek.json", "https://nfs.faireconomy.media/ff_calendar_nextweek.json"]
    rows = []
    for url in feeds:
        try:
            rows += get_json(url)
        except Exception as e:                       # next week's feed is not always published
            print(f"calendar feed skipped: {url}: {e}", file=sys.stderr)
    start = dt.datetime.combine(session_day - dt.timedelta(days=1), dt.time(18, 0), NY)   # Monday: Sunday 6 PM
    end = start + dt.timedelta(days=7)
    seen, out = set(), []
    for e in rows:
        try:
            t = dt.datetime.fromisoformat(e["date"]).astimezone(NY)
        except (KeyError, ValueError):
            continue
        cur, imp = e.get("country"), e.get("impact")
        keep = (cur == "USD" and imp in ("High", "Medium", "Holiday")) or (cur in ("JPY", "CNY", "AUD", "EUR", "GBP") and imp == "High")
        key = (e.get("title"), e.get("date"), cur)
        if not keep or not (start <= t < end) or key in seen:
            continue
        seen.add(key)
        out.append({
            "time": t.isoformat(), "timeNY": t.strftime("%a %I:%M %p").replace(" 0", " "),
            "currency": cur, "title": e.get("title"), "impact": imp,
            "forecast": e.get("forecast") or None, "previous": e.get("previous") or None,
            "inSession": t < start + dt.timedelta(hours=23),
        })
    out.sort(key=lambda x: x["time"])
    return out


def main():
    now = dt.datetime.now(NY)
    session_day = next_trading_day(now)
    contract_info = None
    try:
        bars, contract_info = merged_bars(session_day)
        source = (f"Yahoo Finance {contract_info['yahoo']} daily bars (CME Micro E-mini Nasdaq-100, {contract_info['name']}); "
                  f"days before the {contract_info['rolloverDate']} rollover are {contract_info['olderBarsFrom']} "
                  f"{'+' if contract_info['offset'] >= 0 else '-'} {abs(contract_info['offset']):.2f} (NinjaTrader's merge back adjusted)")
    except Exception as e:  # fall back to Yahoo's continuous contract, and say so
        print(f"contract bars failed ({e}); using MNQ=F")
        bars = daily_bars("MNQ=F")
        source = "Yahoo Finance MNQ=F daily bars (Yahoo's continuous contract; it may not be the month your chart shows)"
    done, lvls = levels_from(bars, session_day)
    start = session_start(session_day)
    doc = {
        "version": 1,
        "market": "MNQ",
        "contract": contract_info,
        "priceSource": source,
        "generatedAt": now.isoformat(timespec="seconds"),
        "session": {"tradingDay": session_day.isoformat(), "start": start.isoformat(), "end": (start + dt.timedelta(hours=23)).isoformat()},
        "levels": lvls,
        "atr14": round(atr(done), 2),
        "riskInterval": ri_estimate(done),
        "events": events(session_day),
        "recap": None,
        "recapNote": "The recap and the 'why' notes are added by the daily Claude research run.",
    }
    os.makedirs(OUT, exist_ok=True)
    for name in ("latest.json", f"{session_day.isoformat()}.json"):
        path = os.path.join(OUT, name)
        # Keep a recap already written for this trading day.
        if os.path.exists(path):
            try:
                old = json.load(open(path))
                if old.get("session", {}).get("tradingDay") == doc["session"]["tradingDay"] and old.get("recap"):
                    doc["recap"] = old["recap"]
                    for lv in doc["levels"]:
                        for o in old.get("levels", []):
                            if o.get("label") == lv["label"] and o.get("note"):
                                lv["note"] = o["note"]
            except (ValueError, OSError):
                pass
        with open(path, "w") as f:
            json.dump(doc, f, indent=2)
    print(f"wrote levels for trading day {session_day}: {len(lvls)} levels, {len(doc['events'])} events")


if __name__ == "__main__":
    main()
