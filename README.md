# trading-levels

Daily MNQ levels, news times and a research recap, read by the NinjaTrader
"PropSim Levels" indicator (see the `Trading-sim` repo, `docs/ninjatrader-handoff.md`).

**Latest file:** https://raw.githubusercontent.com/webeasy2431-gif/trading-levels/main/daily/latest.json

**The trader's HP / MHP and RI for the charts:** https://raw.githubusercontent.com/webeasy2431-gif/trading-levels/main/daily/chart-levels.json
(made from the two logs below, see [The trader's published levels](#the-traders-published-levels-trader_levelscsv)).

**ETF pivots file:** https://raw.githubusercontent.com/webeasy2431-gif/trading-levels/main/etf/latest.json
(QQQ volume levels in NQ / MNQ prices, see [ETF pivots](#etf-pivots-etflatestjson)).

**NinjaTrader indicators:** [`ninjatrader/`](ninjatrader/): PropSim Levels, PropSim Footprint, PropSim Velocity,
PropSim ETF Pivots, PropSim CVD and PropSim Iceberg (install steps in its README).

## How it updates

1. **Every day at 5:20 PM New York (6:20 PM in summer)**, with backups at 6:50 PM and 9:20 PM
   because GitHub often starts scheduled runs hours late, the GitHub Action
   `.github/workflows/daily-levels.yml` runs `scripts/daily_levels.py` and saves
   `daily/latest.json` and `daily/<trading day>.json`. It can also be run by hand from
   the Actions tab ("Daily MNQ levels" -> Run workflow).
2. **Shortly after**, a daily Claude research run adds the recap, the "why" notes and a
   news log (`news/`), so the recap is ready before Tokyo opens (scheduled task "Daily MNQ recap", 6:45 PM New York).

The trading day runs 6 PM New York to 5 PM New York, so one run covers Asia, London and
New York.

## What is in `latest.json`

| Field | Meaning |
|---|---|
| `session` | The trading day the file is for, with its start and end times. |
| `levels` | Previous day high / low / close, previous week and this week's high / low, previous month high / low. MNQ futures prices (NQ highs and lows can differ by a few ticks). Each has `label`, `kind` (support / resistance / reference) and `why`. |
| `atr14` | Average daily true range over 14 days, in points. |
| `riskInterval` | The trader's last VARIS risk interval for NQ / MNQ (`manual`) and our estimate (`estimate`), calibrated to the trader's past values in `ri_history.csv`. |
| `events` | High-impact releases (plus medium-impact US ones and US holidays) from the session start through the next 7 days, in New York time, with forecast and previous values. `inSession` marks the ones inside this trading day. |
| `recap` | Filled in by the daily research run. |

## Data sources

- Yahoo Finance chart API, daily bars of the MNQ contract month NinjaTrader charts use. NinjaTrader
  rolls 8 days before the third-Friday expiry (into 03-27 on 10 Dec 2026). Days before that rollover
  date come from the previous contract, moved by NinjaTrader's offset (the new contract's close minus
  the old one's on the trading day before the rollover date), as a chart with NinjaTrader's "Merge back
  adjusted" policy shows them. The file's `contract` field gives the month, the offset and the
  rollover date. Yahoo's continuous `MNQ=F` is only a fallback: it rolls on its own schedule (it
  moved to March on 14 Dec 2026). Yahoo's daily close for futures is the settlement price. The bar of the session
  still in progress is left out, so the previous day is always a finished trading day.
- ForexFactory weekly calendar feed (`nfs.faireconomy.media`).
- Not used: CME Group's website (its terms prohibit scraping) and CBOE (blocks scripts).
  So options-based "hedge pressure" levels are entered by hand in the indicator.

Free feeds can change or stop without notice. If a run fails, the Actions tab shows why,
and the previous file stays in place.

## Updating the trader's risk interval

Add a line to `ri_history.csv` when he shows a new value on stream
(`date,product,ri,source`). The estimate recalibrates on the next run.

CME maintenance margins seen on cmegroup.com go in `cme_margins.csv`
(`date,product,contract,maintenance_long_usd,maintenance_short_usd,source`). His RI has matched
the front-month long margin / dollars per point / 7.276, shown rounded down to the tick.

## The trader's published levels (`trader_levels.csv`)

One row per trading day and market for the levels he shows on stream, so they are kept for
training and checking: DD band lines (`dd_upper`, `dd_lower`, their centre and the RI they imply),
`dyn_hp` / `dyn_mhp` (published at 5:30 PM New York for the next session), `hp` / `mhp`
(published at the 9:30 AM open), any other labelled lines, his label conditions (Support /
Resistance, Res, DD bias) and where each number came from. Prices are on the contract named in
`contract`. Only numbers read from his charts go in; an empty cell means not seen.

After adding a row here or in `ri_history.csv`, run `python3 scripts/chart_levels.py` and commit
`daily/chart-levels.json` with it: that is the file PropSim Levels draws HP / MHP and the RI from.
A number far from the ones before it is refused as a probable misread. (A push that changes either log
also starts the daily workflow, which does the same.) Tests: `python3 -m unittest discover -s tests/chart_levels`
and `sh tests/levels/run.sh`.

## ETF pivots (`etf/latest.json`)

QQQ volume levels and the QQQ open / close in Nasdaq-100 futures prices, drawn by the
"PropSim ETF Pivots" indicator.

**Updates:** every half hour on weekdays until 4:20 PM New York, by
`.github/workflows/etf-pivots.yml` (`scripts/etf_loop.sh` running `scripts/etf_pivots.py`).
GitHub often starts scheduled runs hours late or skips them, so the schedule only starts the
day's run (from 8:05 AM New York in winter, 9:05 AM in summer, with hourly retries); once
running it updates by itself and hands over to a new run before GitHub's 6-hour limit. It can
also be run by hand from the Actions tab ("ETF pivots (QQQ volume levels)" -> Run workflow).

**Why QQQ only:** QQQ is about 75% of the dollar volume of the Nasdaq-100 ETFs (1-month median
to 8 Dec 2026: QQQ 75%, TQQQ 12%, SQQQ 6%, QQQM 3%, QLD, PSQ and QID about 1% each). TQQQ and
SQQQ are leveraged and reset every day, so their prices do not convert to index prices with a
fixed ratio.

**How the levels are worked out** (Yahoo Finance: QQQ 1-minute and daily bars, and NQ futures
1-minute bars for the next two quarterly contracts):

- **Volume levels:** each QQQ minute's volume is spread evenly over that minute's high-to-low
  range in 1-cent steps, smoothed over +/-10 cents, and the highest peaks at least 40 cents
  apart (about 16 NQ points) are kept. The highest is the **POC** (point of control), the
  others are **HVNs** (high-volume nodes). Written for the last full session, each earlier
  session in the data (up to four more, the last week), today so far (from 30 minutes after the
  open) and the last five full sessions together. Levels of the last and earlier sessions say
  whether they are **untested**: QQQ has not traded at that price in regular hours since (today
  so far included).
- **Futures prices:** for each contract, the median of (NQ close / QQQ close) over the minutes
  of the latest session in which both traded, times the QQQ price. **QQQ Close** uses the
  official close and the median ratio over the session's last 10 minutes; **QQQ Open** the
  official open and the median over its first 10 minutes. A single minute is not used: the
  ratio of Yahoo's two 9:30 opens was 60 to 90 points off on 2 and 7 Dec, and two fetches of
  the same 3:59 PM futures minute differed by 2.25 points. Checked on 7 / 8 Dec 2026: Close
  26,494.25 and Open 26,575.25 (Dec contract), against QQQ Close 26,494.5 and QQQ Open 26,574.5
  (26,573.75 on MNQ) on the trader's chart: within 1.5 points.
- **Both contract months:** prices are written for the front two quarterly contracts (for
  example 12-26 and 03-27, about 280 points apart), so the indicator draws the one on the chart
  after NinjaTrader rolls (Thursday 10 Dec 2026 for 12-26 -> 03-27).
- **Bad volume in Yahoo's data:** Yahoo's QQQ 1-minute data often has 15 to 25 minutes a day
  whose volume is the day's running total, not the minute's (28.6 million shares at 3:00 PM on
  7 Dec, when a normal minute is about 60,000). Those minutes are left out, their count is in
  `sessions[].badVolumeMinutes`, and a session whose remaining volume is over 110% of Yahoo's
  daily volume gets no volume levels.

These are our own volume levels from free data. They will not match another trader's tool
exactly: on 8 Dec, two of the four volume lines read off the streamer's chart were within 7
points of ours (today-so-far levels from free data, compared by eye from a screenshot).

| Field | Meaning |
|---|---|
| `previousSession`, `developingSession` | The last full regular session (9:30 AM to 4 PM New York) and today's, if it is in progress. |
| `sessions` | Per session: minutes, bad-volume minutes left out, volume used, Yahoo's daily volume, official open and close. |
| `contracts` | Per NQ contract: month, NinjaTrader roll day, `ntFront`, the ratio and how many minutes it came from, the close and open ratios, and `check` (its price at the end of the last session, which the indicator compares with the chart). |
| `levels` | `label`, `kind` (open / close / poc / hvn), `group` (openclose / previous / earlier / today / composite), `session`, `rank`, `qqq` (the QQQ price), `untested` (previous and earlier only) and `prices` (per contract month, rounded to 0.25). |
