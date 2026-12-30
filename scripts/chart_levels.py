"""Turns the logged levels into the file PropSim Levels reads, so nothing has to be pasted:

  trader_levels.csv (HP / MHP read off the trader's charts)  ->  daily/chart-levels.json  "days"
  ri_history.csv    (his risk intervals)                     ->                           "ri"

Only numbers read off his charts go in; nothing is worked out or guessed here. For each trading day:
  - the evening pair (Dynamic HP / Dynamic MHP) until the 9:30 ones (HP / MHP) are logged; each 9:30
    line takes the place of its evening one, as on his platform;
  - when a day was logged more than once, the last row that has the number counts.
A level can carry "estimate": true. PropSim Levels then draws it dashed and labels it "(est.)". None do yet.

A number far from the ones before it is most likely a misread digit: the script stops and leaves the
file as it was. Run it after adding a row (the "Daily MNQ levels" workflow also runs it).
"""
import csv
import datetime as dt
import json
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PAIRS = (("hp", "HP", "dyn_hp", "Dynamic HP"), ("mhp", "MHP", "dyn_mhp", "Dynamic MHP"))
MAX_JUMP = 0.10  # a level this far (as a share) from the market's previous one is treated as a typo


def number(text, where):
    text = (text or "").strip()
    if not text:
        return None
    if not re.fullmatch(r"\d+(\.\d+)?", text) or float(text) <= 0:
        raise ValueError(f"{where}: '{text}' is not a price")
    return float(text)


def trading_day(text, where):
    try:
        day = dt.date.fromisoformat(text)
    except ValueError:
        raise ValueError(f"{where}: '{text}' is not a date (YYYY-MM-DD)") from None
    if day.weekday() > 4:
        raise ValueError(f"{where}: {text} is a weekend; Sunday evening belongs to Monday")
    return text


def build_days(rows):
    merged = {}
    for n, r in enumerate(rows, 2):
        where = f"trader_levels.csv line {n}"
        day, market, contract = trading_day(r["trading_day"], where), r["market"].strip(), r["contract"].strip()
        if not re.fullmatch(r"[A-Z0-9]{1,4}", market):
            raise ValueError(f"{where}: market '{market}'")
        got = {f: number(r[f], where) for pair in PAIRS for f in (pair[0], pair[2])}
        if not any(got.values()):
            continue
        if not re.fullmatch(r"(0[1-9]|1[0-2])-\d\d", contract):
            raise ValueError(f"{where}: contract '{contract}' (use MM-YY, like 03-27)")
        at = merged.setdefault((day, market, contract), {})
        at.update({f: v for f, v in got.items() if v is not None})

    days, before = [], {}
    for (day, market, contract), got in sorted(merged.items()):
        levels = []
        for f930, label930, fdyn, labeldyn in PAIRS:
            for f, label in ((f930, label930), (fdyn, labeldyn)):
                if f in got:
                    levels.append({"label": label, "price": got[f]})
                    break
        for f, v in got.items():
            ref = before.get(market)
            if ref and abs(v / ref - 1) > MAX_JUMP:
                raise ValueError(f"trader_levels.csv {day} {market} {f} {v}: over {MAX_JUMP:.0%} from {ref} before it; misread?")
        before[market] = next(iter(got.values()))
        days.append({"tradingDay": day, "market": market, "contract": contract, "levels": levels})
    return days


def build_ri(rows):
    by_market = {}
    for n, r in enumerate(rows, 2):
        where = f"ri_history.csv line {n}"
        value = number(r["ri"], where)
        if value is None:
            continue
        by_market.setdefault(r["product"].strip(), {})[trading_day(r["date"], where)] = value
    out = {}
    for market, days in sorted(by_market.items()):
        last = None
        out[market] = []
        for day in sorted(days):
            if last and not last / 2 <= days[day] <= last * 2:
                raise ValueError(f"ri_history.csv {day} {market} {days[day]}: under half or over twice {last} before it; misread?")
            last = days[day]
            out[market].append({"date": day, "ri": last})
    return out


def read(name):
    with open(os.path.join(ROOT, name), newline="", encoding="utf-8") as f:
        return list(csv.DictReader(f))


def main():
    try:
        data = {
            "about": "HP / MHP and risk intervals read off the trader's charts, for PropSim Levels. Made by scripts/chart_levels.py from trader_levels.csv and ri_history.csv; do not edit.",
            "days": build_days(read("trader_levels.csv")),
            "ri": build_ri(read("ri_history.csv")),
        }
    except ValueError as e:
        print(f"::error::{e}")
        return 1
    path = os.path.join(ROOT, "daily", "chart-levels.json")
    text = json.dumps(data, indent=1) + "\n"
    old = open(path, encoding="utf-8").read() if os.path.exists(path) else None
    if text != old:
        with open(path, "w", encoding="utf-8", newline="\n") as f:
            f.write(text)
    last = data["days"][-1] if data["days"] else None
    print("chart-levels.json", "unchanged" if text == old else "saved", "| latest:", json.dumps(last))
    return 0


if __name__ == "__main__":
    sys.exit(main())
