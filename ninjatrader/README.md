# NinjaTrader 8 indicators

Seven indicators and a drawing tool, all drawing only (no order code: they never place, change or
cancel orders), plus one add-on that does act on orders: **PropSim Lockout** (see its section).

- **PropSim Levels** (`PropSimLevels.cs`): session levels, VWAP with VARIS-style bands, S/R,
  trendlines, opening gaps (NWOG / NDOG), the trader's HP / MHP and RI by themselves once they
  are logged, the daily file's levels, recap and news.
- **PropSim Footprint** (`PropSimFootprint.cs`): footprint candles (bid x ask) with bold 400%
  imbalances, POC, delta and volume per candle, and Chris Creamer's entry sequence.
- **PropSim Velocity** (`PropSimVelocity.cs`): how fast each candle's fastest few seconds moved
  compared with normal, who pushed it (buyers or sellers), fast / quiet candles and chop zones.
- **PropSim Bubbles** (`PropSimBubbles.cs`): circles on the price chart where a lot of volume came
  in at once, sized like PropSim Velocity's blue Pace line. Changes nothing else on the chart.
- **PropSim ETF Pivots** (`PropSimEtfPivots.cs`): QQQ volume levels (POC and high-volume nodes)
  and the QQQ open / close, in NQ / MNQ prices for the contract on the chart.
- **PropSim CVD** (`PropSimCvd.cs`): cumulative volume delta as a line in its own panel, reset
  each session, with marks where price and CVD diverge.
- **PropSim Iceberg** (`PropSimIceberg.cs`): hidden buyers and sellers, prices where far more
  contracts traded than the order book ever showed while price held. Live data only.

Jump to: [PropSim Footprint](#propsim-footprint) · [PropSim Velocity](#propsim-velocity) · [PropSim Bubbles](#propsim-bubbles) · [PropSim ETF Pivots](#propsim-etf-pivots) · [PropSim Iceberg](#propsim-iceberg)

# PropSim Levels (NinjaTrader 8 indicator)

Draws on your MNQ chart:

- **Session levels:** previous day high / low / close, Asian range (6 PM New York to 07:00 London, "forming" until then), London open (08:00 London), optional London session range, New York opening range (9:30 to 10:00 New York for index futures, 8:20 to 8:50 for others).
- **Session VWAP with VARIS-style bands:** bands at 1/3, 1/2 and 2/3 of the risk interval from VWAP, with the zone between 1/2 and 1 risk interval from VWAP shaded. The settings mirror the trader's VARIS V3.0 panel (same groups; the starting values are his panels': NQ / MNQ 287.25, ES / MES 68.75, GC / MGC 30.2 and CL / MCL 1.04 from his panel for trading day 16 Dec; SI 0.495, VIX 4.25, YM 423, RTY 59.6, BTC 1655, NG 0.043 for 10 Dec, the last day he updated those). It works on any market, gold included; only the daily file's levels and recap are Nasdaq-only.
  VWAP and the bands also follow the candle that is still forming: the last short piece (slightly faded) moves with each trade. Candles that have closed keep the values they had when they closed.
  **On a micro chart VWAP comes from the full-size contract of the same month** (GC 02-27 on an MGC 02-27 chart, NQ on MNQ, ES on MES), as on the trader's charts. The prices are the same but the volume is not, and VWAP is weighted by volume: on 18 Dec at 6:05 AM New York, gold's VWAP from 6 PM was 3,692.0 from GC and 3,696.9 from MGC, about a sixth of an RI apart, and his chart showed about 3,691. (NQ / MNQ were 3.5 points apart that morning and ES / MES 1.8, small against their RI.) The indicator loads the full-size contract's 1-minute bars in the background, so it must be in your data feed; until it has traded in the session, or without its data, the chart's own VWAP is used. The info box says which one is in use ("VWAP: from GC 02-27 (full-size)").
- **DD bands:** two flat lines all session at the **previous session's last price** (the last trade on your chart before the 5 PM New York close) **plus and minus the risk interval**. That is how the trader's published DD lines are drawn: for 7 Dec they were 26,925.00 +/- 295.22 = 27,220.22 / 26,629.78, and 26,925.00 is inside NQ's last minute on Friday (26,918.75 to 26,937.75); for 24 Nov his lower line was 26,572.50 = NQ's last price before the 5 PM close on 23 Nov (26,845.00, not that day's settlement of 26,808.00) - 272.50. For 8 Dec the rule was used the night before to predict 26,503.50 (NQ's last price before Monday's 5 PM close; settlement was 26,490.75) +/- 292.5 = 26,796.00 / 26,211.00, and his published lines were exactly that. On gold the same day his lines were 3,834.70 / 3,776.50 = 3,805.60 +/- 29.1, one tick under the 3,805.70 that GC and MGC closed their last minute at on Yahoo's data. The info box shows the numbers ("DD Band: upper / lower = previous close +/- RI"). On a micro chart (MNQ, MES, MGC, MCL and the other micros) the centre is the **full-size contract's** last price by default (NQ, ES, GC, CL ...), because his lines are drawn from the full-size contract: on 18 Dec his gold DD line was 3,684.4 = GC's last price before Thursday's 5 PM close (3,714.2) - 29.8, while MGC's last price was 3,713.9. The micro's last price can differ more than that after a fast last minute: MNQ was 3.5 points under NQ on Friday 4 Dec. Without the full-size contract's data the chart's own last price is used, and the info box says so. You can also paste his numbers (`DD 27220.22, DD 26629.78`). The lines need the previous session on the chart. To go back to the old VWAP +/- RI lines: settings -> **5. VARIS - Band visibility -> DD bands centre -> Vwap**.
- **Support / resistance** from swing highs and lows (merged when close together, labelled with how many times price turned there), and **trendlines** through the last two higher lows / lower highs (removed once broken).
- **Opening gaps** (purple, Gaps in the PropSim list): the **6 PM open**, the **NWOG** (new week opening gap: Friday's last price to Sunday's 6 PM open, this week's and last week's) and the **NDOG** (new day opening gap: the previous session's last price to that evening's 6 PM open; today's is labelled "NDOG", earlier days' carry the day the gap opened, e.g. "NDOG Mon 7 Dec" for Monday's 5 PM close to Monday's 6 PM open, and they stay on the chart after price trades through them), drawn as shaded boxes with a line at each edge and, when the gap is wider than 8 ticks, a dotted line halfway. Worked out from your chart's own candles.
- **Daily file** (`daily/latest.json` in this repo, refreshed every 10 minutes): weekly / monthly levels, news times shaded on the chart, and the **recap box** with the day's research, next releases with a countdown and why the key levels matter. The box shows when the file was made (New York time) and warns if the file's previous-day high / low and your chart's differ by more than 8 ticks. The file's prices are NQ / MNQ, so its levels are only drawn on NQ and MNQ charts.
- **HP / MHP by themselves (since 30 Dec 2026):** the trader's HP (teal) and MHP (orange) for this session, with nothing to paste. They are read off his charts and logged in this repo, and the indicator checks for new ones every 10 minutes: Dynamic HP / Dynamic MHP in the evening, then HP / MHP in their place once the 9:30 ones are logged. They appear only on the market, trading day and contract month they were logged for (NQ's on NQ and MNQ, gold's on GC and MGC). The info box lists them, or says "none logged yet". Nothing is estimated: no logged number, no line. If we ever add our own estimate it will be dashed and labelled "(est.)".
- **RI by itself:** the VARIS and DD bands use his logged risk interval for each trading day, and his last one until a new one is logged. The info box says which day it is from. It replaces the setting, not a pasted RI.
- **Pasted levels:** type levels from the stream, e.g. `HP 26807.91, MHP 26684.28`. Coloured as on the trader's chart: **MHP** lines (MHP, Dyn MHP, Dynamic MHP) orange and **HP** lines (HP, Dyn HP, Dynamic HP) teal. Other pasted levels (WHP, DD, ...) are orchid. All three colours can be changed under *9. Colours*.
- **Alerts** with a sound when price comes within 8 ticks of a level (with its reason, if it has one).
- **Levels broken warning** (Broken warning in the PropSim list): once price is **half an RI past a DD band**
  (145 points at RI 290), a **red banner** across the top of the chart, the broken DD line drawn **thick and red**
  from where price went through it (its label reads "DD Band BROKEN"), and the same warning, with more detail, at
  the top of the info box. Example banner: *"▼ LEVELS BROKEN: 1.25 RI (363.25 pts) below the lower DD Band
  26647.00. Once 1 RI past, NQ came back to the band the same session 29% of the time."* It includes the candle
  that is still forming. It ends when price trades back to the band, or at the 6 PM reset. Alerts (sound and
  NinjaTrader's Alerts window): when the warning starts, and again at 1 RI and 2 RI past the band.
  See *How often a broken DD band comes back* below for where the percentages come from.
- Optional: daily pivots, session fib.

Every feature can be switched on and off: checkboxes in the indicator settings, or the
**PropSim ▾** button the indicator adds to the chart toolbar. Click it for a tick list (Levels,
VARIS, S/R, Trend, Fib, Gaps, File, Recap, News, Paste, Broken warning); click a line to switch that part on or
off. The list stays open, so you can change several, then click on the chart to close it. It always
stays on the toolbar: if a narrow chart runs out of room, NinjaTrader's own icons move under the
small arrow at the toolbar's right end instead. The indicator
only draws; it never places or changes orders.

**Which line is which.** Orange lines (Levels in the list) are worked out from the candles loaded
on your chart. Blue dashed lines (File in the list) come from the daily file in this repository.
While Levels is on, the file's PD High / PD Low / PD Close are hidden so the same level isn't
drawn twice. The two PD Close values usually differ a little: orange is the last trade on your
chart before the 5 PM close, blue is the exchange settlement price (Yahoo's daily close).
Purple lines and boxes are the opening gaps.

**Labels** sit in one column just to the right of the newest candle, top to bottom in price
order, pushed apart so they never overlap; a short line joins a label to its level when it had
to move. When two levels land on the same price they share one label, e.g. "PD Low / Prev Week
Low". If the labels cover your newest candles, give the chart more empty space on the right:
right-click the chart -> **Properties** -> **Right side margin** (e.g. 200), or drag the chart left.
This matters most on a footprint chart, where the labels would otherwise sit on the last
candle's numbers.

**White or black chart:** both indicators work on either. Change the background with
right-click the chart -> **Properties** -> **Chart background**, and set **Chart text** to a light
colour at the same time so NinjaTrader's own price and time labels stay readable. On a white
chart, light label colours are darkened automatically.

## Install

1. Download `PropSimLevels.cs` from this folder (open it on GitHub, then the download
   button, "Download raw file").
2. Put it in `Documents\NinjaTrader 8\bin\Custom\Indicators\`.
3. In NinjaTrader: **New -> NinjaScript Editor**. Press **F5** (or the Compile button).
   Wait for the sound / "compiled successfully" at the bottom.
   - If errors appear at the bottom of the editor, take a screenshot of that error list
     and send it to Claude. It was written without access to NinjaTrader, so a first
     compile may need a fix or two.
   - When it compiles a new file, NinjaTrader adds its own block called "NinjaScript generated
     code" at the bottom. That is normal; the files here leave that block out so it only
     appears once. Errors such as *already contains a definition for 'cache...'* mean a file
     has the block twice (an old copy): download the file again, replace it, and press F5.
4. Open an MNQ chart (5 minute is a good start). Right-click the chart -> **Indicators**
   -> find **PropSim Levels** -> **Add** -> **OK**.

## Settings worth knowing

- **HP / MHP and RI by themselves:** switch the lines on or off with **HP / MHP** in the PropSim list on
  the toolbar (or *1. Features -> HP / MHP (automatic)*), and the RI under *2. VARIS -> Use the trader's
  logged RI (automatic)*. **Empty the paste box once** after installing: a pasted RI still wins, so an old
  one would keep the bands on an old number. The info box points out pasted numbers that differ from the
  logged ones. The paste box is still the fastest way to use a number the moment you see it.
- **2. VARIS - Risk interval by product family:** used only when nothing is pasted and nothing is
  logged for the market (or *Use the trader's logged RI* is off). A logged RI under half or over double
  the number here is not used.
- **4. VARIS - Session anchor -> VWAP and DD from the full-size contract:** on (the default) =
  on a micro chart, VWAP, the VARIS bands and the DD centre come from the full-size contract, as the
  trader's do. Off = the chart's own contract. If NinjaTrader ever shows "Unable to load bars series"
  for the full-size contract, switch it off.
- **If every line vanishes from a chart after a while** (only the indicator's name is left, and F5 brings
  it back): NinjaTrader switches an indicator off when an error gets out of its code. Since 28 Dec 2026
  PropSim Levels catches its own errors, keeps drawing, says so in the info box and writes the details to
  the **Log** tab of the Control Center; it also keeps running on hidden tabs and minimized charts, so its
  alerts sound there too. If a chart still goes blank, look in the Log tab at about that time for a line
  naming PropSim Levels or "Unable to load bars series", and send Claude a screenshot of it.
- **5. VARIS - Band visibility -> RI source:** Manual (your numbers), Daily file estimate,
  or Show both (the estimate drawn dashed beside yours). *Live VWAP and bands on the forming
  candle* switches the live piece on / off. *DD bands centre:* Previous close (flat lines, the
  default) or Vwap (lines that follow VWAP, the old way).
- **6. Levels -> Paste levels:** `RI 291.75, MHP 26684.28, WHP 26807.91` (label then price; commas,
  semicolons or new lines between them). Prices with thousands commas are fine. `RI` sets
  tonight's VARIS risk interval for that chart instead of drawing a line. The paste box belongs
  to one chart, but it travels when you copy the indicator or save it as a template, so there
  are two guards:
  - A pasted `RI` under half or over double that market's own setting (for example Nasdaq's
    295.22 on a gold chart set to 29.1) isn't used. The info box says so. On an "Other" market
    any pasted RI is used.
  - A pasted price under half or over double the chart's price isn't drawn. The info box lists
    it instead.

  The info box always shows the RI in use and where it comes from (the trader's logged one, setting,
  pasted, pasted margin or daily file).
- **Paste levels -> `MARGIN 42557`:** instead of an RI you can paste CME's maintenance margin
  (the **long** column on cmegroup.com's Margins tab, for the contract month the trader uses).
  The RI becomes margin / the chart's dollars per point / 7.276, rounded to the tick: on NQ
  $42,557 / $20 / 7.276 = 292.5, on MNQ $4,256 / $2 / 7.276 = 292.5. That rule reproduced the
  trader's NQ, ES, gold and crude numbers for 10 Dec and his NQ number for 11 Dec (from the March
  margin, after the roll). It did not fit his Dow or Russell numbers, so use his panel for those.
  Paste the margin of the chart's own product (MNQ's on an MNQ chart, NQ's on an NQ chart); one
  that gives an RI far from the chart's setting isn't used and the info box says why. A pasted
  `RI` wins over a pasted margin. The divisor is a setting under *2. VARIS* (Margin divisor).
- **6. Levels -> Weekly opening gaps to show:** how many NWOGs (2 = this week's and last week's;
  0 = none). **Daily opening gaps to show:** how many NDOGs, newest first (3 = today's and the
  two days before; Sunday's gap is the NWOG and isn't counted; 1 = today's only; 0 = none).
  **Gap middle line** (on). **Label font size** (12).
- **8. Daily file:** the URL of the daily file (already set), how often to refresh, news
  shading width, alert distance and sound (a file in NinjaTrader's `sounds` folder), and how
  far apart (ticks) the file and the chart may be before the box warns (8).
- **10. Levels broken warning:** on / off, how far past a DD band before it warns (0.5 RI; from
  0.25 to 2), the alert (on) and the warning colour (red). The warning needs flat DD bands
  (*DD bands centre: Previous close*, the default); with DD lines that follow VWAP it is off.
- To save your settings as the default, use **Template -> Save** at the bottom of the
  indicator dialog.

## How often a broken DD band comes back

Our study on 1-minute futures data, January 2022 to December 2026 (NQ: 1,193 sessions; ES / MES: 1,258
sessions). For each session, the first touch of each DD band (previous session's 5 PM close +/- RI), then
how far price went past the band, and whether it traded back to the band before 5 PM. The trader's exact RI
only goes back to November 2026, so the RI is 1.1% of price for NQ and 1.0% for ES (his ratios in December
2026: 290.75 at about 26,400, and 70 at about 7,000).

| Price got this far past the band | NQ: times | NQ: came back the same session | ES: times | ES: came back |
|---|---|---|---|---|
| 0.25 RI | 640 | 70% | 452 | 64% |
| 0.5 RI | 475 | 49% | 313 | 44% |
| 0.75 RI | 352 | 36% | 223 | 33% |
| 1 RI | 261 | 29% | 145 | 23% |
| 1.5 RI | 141 | 19% | 78 | 13% |
| 2 RI | 83 | 14% | 51 | 10% |

The banner and alerts use the NQ column on NQ / MNQ charts and the ES column on ES / MES charts. On other
markets the warning shows without a percentage (no study for them). "Came back" means price traded at
the band again; it says nothing about how much further it went first. On 9 Dec 2026 (lower band 26,638.00
at RI 290) price went through the band at 8:28 PM, was half an RI past at 8:41 PM and 1 RI past at 8:47 PM,
and came back to the band at 9:54 PM. Price went back through the band a minute later, and the warning
would have started three more times (3:48 AM, 9:18 AM and 10:24 AM on 10 Dec). The last break, from 10:10 AM,
went 2.6 RI past (756.50 points) and didn't come back that session.

## Notes

- Time zones are converted with Windows' zone data, so London / New York daylight-saving
  changes are handled. NinjaTrader's own time zone setting is respected.
- Previous-day levels need the chart to load at least two days. On short tick charts
  that load less, the indicator uses the previous-day levels from the daily file instead.
- The daily file is for one trading day (6 PM to 5 PM New York). Between 5 PM and the next
  update, or at weekends before the Sunday open, the recap box says the file is for
  another day and the file's levels are hidden.
- Opening gaps need the session open on the chart: for this week's NWOG the chart must load
  back to Sunday 6 PM, for last week's as well about 10 days. A gap is only drawn when trading
  really stopped before the open, so 24-hour markets show the 6 PM open line but no gap boxes.
- The price-axis marker for VWAP shows the value at the last closed candle; the live value is
  on the label column.
- Hedge-pressure levels (HP / MHP) are not in any free data the script can download, so
  paste them from the stream.
- Your own fills: to show them as small triangles instead of text across the candles,
  right-click the chart -> **Data Series** -> **Plot executions** -> **Markers only**.
- Not yet included: markers for the simulator's mechanical setups (planned).

# PropSim Footprint

A footprint chart built from what Chris Creamer (Robbins World Cup champion) describes in his
interview and on the clips:

| He says | On the chart |
|---|---|
| "footprint candles... bid by ask volume and delta" | Each 5-minute candle shows the volume traded at every price: **left = bid (aggressive sellers), right = ask (aggressive buyers)**. Delta and volume are printed under each candle. |
| "basically like a ladder of delta at each price" | **Display -> DeltaLadder** shows ask minus bid at each price instead. |
| "lights up these numbers in bold when there is an imbalance of 400% or more" | Numbers turn **bold** (green for buyers, red for sellers) at a **400% diagonal imbalance**: the ask at a price is at least 4x the bid one row lower, or the bid at a price is at least 4x the ask one row higher. To make them stand out they also get a light green / red box behind them, and a slightly larger font where the row is tall enough (zoom in on the price axis if they stay normal size). |
| POC, bid/ask volume profile, "delta candles at lower wicks" | Gold box = the candle's **point of control**, blue shading = its **volume profile**, gold square beside the candle = **POC in a wick** (outside the body, a sign of absorption there). |
| "20,000 contracts per five minutes" as the participation threshold | During New York hours (9:30 AM to 4 PM) candles under 20,000 contracts are greyed out and give no entry signal. Outside those hours there is no threshold unless you set one (separate setting), because overnight volume is always lower. |
| Sellers aggressive at the zone, then "a real aggression coming back the other way from the buyers, and I wait... I want to see us try again. And when we try again and we fail for the second time and flip again, I'm going long." | Optional markers, each starting with the direction of the trade it is building towards: **LONG: sell aggr.** (new low with negative delta), **LONG: 1st flip, wait** (positive delta with bold buy numbers, low holding), then an **arrow and "LONG: 2nd flip"** once sellers have tried again near the low and failed and buyers flip again, with the stop one tick under the lowest low of the sequence. Mirrored for shorts (**SHORT: buy aggr.** ...). While the live candle meets every condition for that second flip so far, a boxed **"LONG: 2nd flip forming?  stop ..."** (or SHORT) shows where the arrow would go, so you can get ready before the close. |
| "every single time they continue putting in the effort, getting that result, I begin to trail behind that aggression" | **Trail guide**: after a signal, a short line that only moves up when a candle has positive delta and closes higher (effort -> result), and "trail hit" when price trades through it. |

The markers are a coded reading of what he describes, to help you see the pattern. They are
not his own indicator, and he also uses location first (his fib 70.5 / 78.6 / 88.6 levels,
GEX, value areas); use PropSim Levels for the levels.

## Install and set up

1. Download `PropSimFootprint.cs`, put it in `Documents\NinjaTrader 8\bin\Custom\Indicators\`,
   and press **F5** in the NinjaScript Editor (as for PropSim Levels). Send Claude a
   screenshot of any errors.
2. **Turn on Tick Replay** so past candles get their footprint:
   - **Tools -> Options -> Market Data** -> tick **Show Tick Replay** -> OK.
   - On the chart: right-click -> **Data Series** -> tick **Tick Replay** -> OK.
   - Tick Replay loads every trade, so load only a few days (e.g. *Days to load* 3) to keep
     it quick.
   - Without Tick Replay the footprint starts from the moment the chart loads; the first
     candle is marked `*` because part of it is missing.
3. **Make room for the numbers:** widen the candles (drag the time axis at the bottom, or
   raise **Bar distance** in the chart properties to about 120-160). The indicator hides
   NinjaTrader's wide candles and draws a thin one in the middle, with the numbers either side
   (setting *Thin candles*). Numbers appear once rows are tall enough; until then a note says
   to zoom in. White and dark chart backgrounds both work: the numbers use the chart's text
   colour, and greens and reds are darkened on a light background (setting *Match chart colours*).
   If the chart's text colour is too close to the background (for example a black background
   with the text left black), the numbers switch to light grey or black so they stay readable.
   The delta / volume strip sits at the bottom of the chart, just above NinjaTrader's copyright
   line: top number = delta (green / red cell), bottom = volume.
4. Right-click the chart -> **Indicators** -> **PropSim Footprint** -> Add -> OK.

## How it decides who was aggressive

- A trade **at or above the ask** = an aggressive buyer (right column); **at or below the bid**
  = an aggressive seller (left column), using the best bid/ask at the time of the trade.
- Historical data without real bid/ask: NinjaTrader then fills in Bid = trade price,
  Ask = Bid + 1 tick, which would show every trade as a sell. The indicator detects this and
  uses the **tick rule** (up-tick = buyer) for those candles instead, and says so on the chart.
  Live candles use the live bid/ask. *Aggressor* in the settings can force either method.
- Rows are 1 point (4 ticks) on NQ / MNQ by default (*Ticks per row*); imbalances are compared
  on those rows. Set it to 1 to see every tick.

## Settings

- **1. Footprint:** Bid x Ask or delta ladder, ticks per row, aggressor method, profile
  shading, POC, POC-in-wick marker, delta / volume strip, participation threshold for New York
  hours (20,000) and for outside New York hours (0 = off), grey out low-participation candles
  (on / off).
- **2. Imbalances:** ratio (4 = 400%), minimum volume (10), diagonal or same-row comparison,
  stacked imbalance zones (3+ bold rows in a row, extended to the right; off by default).
- **3. Creamer entry sequence:** markers on / off, how far back a "new low" looks (6 candles),
  reset after 12 candles, bold rows needed for a flip (2), retest zone (40 ticks = 10 points),
  break tolerance (4 ticks), trail guide, alert on the second flip, show a 2nd flip forming on
  the live candle (on).
- **4. Display / 5. Colours:** minimum row height and column width for numbers, font size,
  thin candles, memory, imbalance numbers: extra size (2 points, used only where the row has
  room) and tinted box (on), match chart colours (white or dark background), colours.

## Notes

- Totals are checked against NinjaTrader's own candle volume; the volume strip shows the
  candle's real volume, and `*` marks a candle whose footprint missed some trades.
- Bold numbers on the candle still forming can change until it closes; the entry sequence only
  uses closed candles. The arrow and alert for a second flip come on the first trade of the next
  candle, at about the signal candle's close.
- "2nd flip forming?" is a preview, not a signal: it shows while the live candle meets every
  condition so far (delta, bold numbers, retest, close direction) and disappears if one stops
  holding. Under the volume threshold it adds "(volume N of 20,000 so far)", because the arrow
  needs that volume by the close (otherwise it gets the grey "2nd flip (low volume)" and no
  arrow). It uses the same rules as the arrow; the stop shown is the one the arrow would print
  if the candle closed at that moment. It only shows on the candle forming
  now (live data or Playback), never on candles loaded from history.
- Renko and Line Break bars don't support Tick Replay (NinjaTrader limitation); use time,
  tick or range bars.

# PropSim Velocity

A panel under the chart that answers "is this move fast, and who is pushing it?", worked out
from the individual trades. It is our own measure of velocity, built from what the word means;
it is not a copy of anyone else's indicator.

## What it shows

- **Velocity (bars):** for each candle, the biggest price move in any **5-second stretch**
  inside it, compared with **normal** (the median of the last 20 candles). **1 = normal speed,
  3 = three times faster than normal.** A 120-point drop that happens in a few seconds scores
  very high; the same candle range made slowly over the whole minute scores low.
- **Bar colour = who pushed** during that fastest stretch, from the aggressive trades:
  **green = buyers** (trades at the ask), **red = sellers** (trades at the bid), **gold = about
  even** (neither side had 60% of the aggressive volume). **Full colour = fast (2x or more),
  muted colour = medium (1.4x to 2x)**. Grey = normal speed, dark grey = quiet.
- **Pace (blue line):** contracts traded in the busiest 5 seconds, compared with normal the
  same way (1 = normal).
- **Lines:** Fast (2x, orange dashes), Normal (1x) and Quiet (0.7x).
- **Candles on the price chart:** fast and medium candles take the bar colour (green / red /
  gold, muted for medium), normal candles turn grey so the coloured ones jump out, and closed
  quiet candles are dimmed. Turn off *Grey normal candles* to keep your chart's own colours for
  normal candles. Candles without a reading keep the chart's colours.
- **Chop shading:** grey shading where the last 15 candles went back and forth and ended up
  close to where they started: the net move is under 30% of the distance travelled close to
  close. The readout says how far price travelled and how far it actually got.
- **Readout** (top right of the panel): this candle's speed, the move (for example
  `down 52 pts in 5 s`), the buyer / seller split, chop, and notes about the data.
- **Alert** (live only): one alert per candle when it reaches 3x normal (Alerts window and
  sound), with who is pushing.

How to use it: treat a fast bar as **"pay attention now"**, together with where price is
(PropSim Levels: DD bands, VWAP bands, HP / MHP). It does not say which way to trade. Chop
shading marks the back-and-forth stretches to stand aside from.

## Install and set up

1. Download `PropSimVelocity.cs`, put it in `Documents\NinjaTrader 8\bin\Custom\Indicators\`,
   and press **F5** in the NinjaScript Editor (as for the other two). Send Claude a screenshot of
   any errors.
2. **Tick Replay on the chart you add it to** (right-click -> **Data Series** -> tick **Tick
   Replay** -> OK; *Show Tick Replay* must be on in Tools -> Options -> Market Data, as for the
   footprint). Without it only candles since the chart loaded get a reading, and the readout
   says so. Load only a few days (e.g. *Days to load* 3) so it loads quickly.
3. Right-click the chart -> **Indicators** -> **PropSim Velocity** -> Add -> OK. It opens in its
   own panel under the price. Built for 1-minute MNQ / NQ; it works on any time, tick or range
   chart.
4. It needs 10 candles with trades before it has a "normal" to compare with; until then the
   readout says *Learning normal speed*.
5. On a chart with **PropSim Footprint** (thin candles), turn **Colour fast candles** and **Dim
   quiet candles** off, so the two don't fight over the candle colours.

## Settings

- **1. Velocity:** burst window (5 seconds), normal = median of the last N candles (20), medium
  at (1.4x), fast at (2x), quiet below (0.7x), buyers / sellers by (Auto: bid/ask at each trade, tick rule where
  the history has no real bid/ask), one side needs (60% of the aggressive volume).
- **2. Candles:** colour fast (and medium) candles, dim quiet candles, grey normal candles (all
  on), medium colour strength (55%).

More or fewer coloured candles: lower **Medium at** (e.g. 1.3) to colour more, raise it to
colour fewer; **Fast at** does the same for the full colours. A shorter **burst window** (e.g. 3
seconds) reacts more to short sharp spikes.
- **3. Chop:** on / off, candles to look back (15), net move under (30%), shading on the whole
  chart too (off: only in the panel), shading opacity (25%).
- **4. Readout and alerts:** readout on / off, alert on / off, alert at (3x), sound file.
- **5. Colours:** buyers, sellers, about even, normal bar, quiet, chop shading.

## Notes

- Normal is the median of recent candles, so after a quiet stretch the first busy candles read
  high: just after 9:30, candles compare against the quieter pre-market until 20 New York
  candles have passed.
- A burst only counts inside one candle: a move that starts in the last seconds of one candle
  and finishes in the next is split between them.
- Buyers / sellers use the same method as PropSim Footprint (see
  [How it decides who was aggressive](#how-it-decides-who-was-aggressive)).
- The window uses the trades' time stamps. If your data stamps trades only to the whole second,
  a 5-second window covers 5-6 seconds of trades.

# PropSim Bubbles

Circles on the price chart where a lot of volume came in at once: the bigger the circle, the bigger
the surge. It is the blue **Pace** line of PropSim Velocity, shown on the candles. It is a separate
indicator because NinjaTrader cuts off an indicator's own shapes at the edge of its panel. It does
not touch the candles, the Velocity panel or anything else on the chart.

## What it shows

- **Size:** contracts traded in the busiest **5 seconds** of the candle, compared with normal (the
  median of the last 20 candles). Bubbles start at **2x normal** (6 pixels across) and reach full size
  at **6x** (20 pixels). The bubble shows while the surge is happening and can only grow until the
  candle closes.
- **Place:** the price where that busiest stretch ended.
- **Colour:** who was more aggressive in it. **Green = buyers, red = sellers, gold = about even**
  (neither side had 60% of the aggressive volume).
- **Alert** (live only): one per candle, when its bubble reaches 5x normal.

**A big bubble says a lot is happening, not which way price goes next.** On 1-minute NQ from 2022 to
2026 (whole-candle volume, up / down by the candle), price was further the same way 5 minutes later
after 48.6% of candles with 1 to 1.4x normal volume and 48.0% of those with 5x or more. What did change
was the size of the move: in New York hours the average 5-minute move was 27 points after a 5x candle
against 15 after a normal one. Use the bubbles with your levels.

## Install and set up

1. Download `PropSimBubbles.cs`, put it in `Documents\NinjaTrader 8\bin\Custom\Indicators\`, and
   press **F5** in the NinjaScript Editor.
2. Right-click the chart -> **Indicators** -> **PropSim Bubbles** -> Add -> OK. It draws on the price
   chart, so leave its **Panel** setting as it is.
3. **Tick Replay** must be on in the chart's Data Series for bubbles on past candles, as for PropSim
   Velocity. Without it only candles since the chart loaded have them, and a note says so.
4. It needs 10 candles with trades before it has a "normal" to compare with.

## Settings

- **1. Bubbles:** size shows, show from (2x), biggest at (6x), smallest / largest (6 / 20 pixels across),
  opacity (75%), thin outline. For fewer bubbles raise **Show from**. **Size shows** can be:
  - **VolumeSurge** (default): the blue Pace line.
  - **CandleVolume:** the whole candle's volume against normal, drawn at the close, green for an up
    candle and red for a down candle. Needs no Tick Replay, but a candle's volume builds up over the
    whole minute, so the bubble usually comes later than with VolumeSurge.
  - **Speed:** PropSim Velocity's bars. With **Show from** 1.4 the bubbles are on exactly the candles
    PropSim Velocity colours.
- **2. Calculation:** the same settings as PropSim Velocity's. If you change them there, change them here
  too, so both show the same candles.
- **3. Alert:** on / off, level (5x), sound file.
- **4. Colours:** buyers, sellers, about even.

# PropSim ETF Pivots

Lines across the chart where the most QQQ shares traded (QQQ is the biggest Nasdaq-100 ETF,
about 75% of their dollar volume), plus the QQQ open and close, turned into NQ / MNQ prices.
Your futures data feed has no QQQ data, so the levels come from a file this repository
updates every half hour in New York hours (`etf/latest.json`; how it is worked out:
[ETF pivots](../README.md#etf-pivots-etflatestjson)).

## What it draws

- **QQQ Close** (gold): the official close of the last full session, e.g. *QQQ Close Mon*.
- **QQQ Open** (gold): today's official open once New York has opened, otherwise the last
  session's.
- **Previous session** (blue): its **POC** (solid, the price with the most volume) and the next
  biggest **HVNs** (dashed, high-volume nodes).
- **Earlier sessions** (light steel blue): the same for each session before that, up to four
  (the last week), newest first, e.g. *QQQ POC Mon*. By default only levels QQQ has not traded at
  in regular hours since (untested), POC + 2 nodes each. They matter when price is back in an
  area an earlier session traded, below or above everything the last session did.
- **Today so far** (green): the same for today's session, from 30 minutes after the 9:30 open,
  updated every half hour.
- **Last 5 sessions together** (pink, off by default): the volume of the last five full sessions
  added together. Last week's levels can be hundreds of points away.
- **Info box** (bottom left, above NinjaTrader's copyright line): which contract's prices are
  drawn, the QQQ-to-futures ratio, when the file was made, and any warning.
- **Off-chart tags:** NinjaTrader scales the chart to the bars, so levels far from the price are
  above or below what you see. A tag at the top (▲) or bottom (▼) edge then names the nearest
  one, how far it is from the last price, and how many more there are, e.g.
  *▲ 6 levels above the chart, nearest: QQQ Open Tue 26575.25 (+162.75)*. To see the lines,
  drag the price scale on the right to zoom out, or turn on **Fit the levels on the chart**.

Levels on the same price share one label. Labels sit at the right edge, pushed apart so they
never overlap, and keep clear of the info box.

## Install and set up

1. Download `PropSimEtfPivots.cs`, put it in `Documents\NinjaTrader 8\bin\Custom\Indicators\`,
   and press **F5** in the NinjaScript Editor (as for the others). Send Claude a screenshot of any
   errors.
2. Right-click an **NQ or MNQ** chart -> **Indicators** -> **PropSim ETF Pivots** -> Add -> OK.
   Any bar type works; it can share a chart with PropSim Levels or sit on a chart of its own.
3. If its labels sit on top of PropSim Levels' labels, set **Labels** to *Left edge* (or widen
   the chart's right margin).

## Settings

- **1. Levels:** QQQ open and close (on), previous session POC + nodes (4 = the POC and 3
  nodes), earlier sessions POC + nodes (3 each) and *only levels not traded at since* (on),
  today so far (3), last 5 sessions together (0 = off). 0 hides a group.
- **2. Display:** labels right or left edge, font sizes, off-chart tags (on), **Fit the levels on
  the chart** (off: on, the automatic price scale takes in every drawn level as well as the bars,
  so all the lines are on screen; far-away levels squeeze the bars; it needs the indicator's
  **Auto scale** box in the Visual section ticked, as it is by default), info box on / off, the
  contract check (allowed difference 25 points; hide levels when it fails: on).
- **3. File:** web address (or a file path) and how often to reload it (15 minutes).
- **4. Colours:** one per group (earlier sessions: light steel blue), and the info box background.

## Notes

- **Contract month:** the file has prices for the front two quarterly contracts. The indicator
  draws the month in the chart's name (*MNQ 12-26*, *MNQ 03-27*). After the roll to 03-27
  (Thursday 10 Dec 2026) a 03-27 chart gets 03-27 prices, about 280 points above 12-26's.
- **Contract check:** the file has each contract's last price at the end of the previous
  session (4 PM New York). If this chart's price then is more than 25 points away, the chart is
  probably another contract month: the info box says so and the levels are not drawn.
- **Accuracy:** the conversion is good to a point or two (the ratio moves a little during the
  day). The levels are our own from free Yahoo data and will not match another trader's tool
  exactly.
- **Not on other markets:** on anything other than NQ / MNQ it draws nothing and the info box
  says why.

# PropSim CVD

Cumulative volume delta (CVD) as a line in its own panel under the price chart: a running total
of aggressive buying (trades at the ask) minus aggressive selling (trades at the bid), in
contracts. Free (NinjaTrader's own Cumulative Delta is part of its paid Order Flow+ package).

## What it shows

- **The line** starts again from zero at each session start: above zero, buyers have been more
  aggressive this session; below zero, sellers. A grey zero line is drawn, and the line is not
  joined across a reset.
- **Reading it** (as the trader draws it): price up with CVD up is a move driven by aggressive
  buyers. If price keeps rising while the CVD flattens, the push is no longer coming from
  aggressive buying; when the CVD then turns down while price is still near its high, sellers
  are hitting the bid and passive buyers are absorbing it, and price often follows. The CVD
  usually turns first. At a low after a selloff the same picture can mean the opposite
  (sellers hitting the bid with no result: the absorption Chris Creamer buys), so location
  matters.
- **Divergence marks**, once a swing is confirmed:
  - **Bearish (red):** price makes a higher swing high while the CVD makes a lower one. A dashed
    red line joins the two price highs with "CVD div (bearish)", and a red line joins the two
    CVD highs in the panel.
  - **Bullish (green):** price makes a lower swing low while the CVD makes a higher one.
  - A swing high is higher than the 3 candles before it and not lower than the 3 after it, so it
    is confirmed, and marked, 3 candles after the high (on the first trade after the third
    candle closes). It is never on the top candle in real time.
  - The CVD value of a swing is the highest (for a low, the lowest) the CVD reached during that
    candle. Swings are compared with the previous swing of the same kind, at most 60 candles
    back, and never across a reset (the values are not comparable).
  - A divergence is a warning, not an entry: price can keep going for a while after one.
- **Note line** at the top of the panel: when the CVD was last reset, and whether Tick Replay is
  off or the tick rule is in use.

## Install and set up

1. Download `PropSimCvd.cs`, put it in `Documents\NinjaTrader 8\bin\Custom\Indicators\`,
   and press **F5** in the NinjaScript Editor. Send Claude a screenshot of any errors.
2. **Tick Replay** as for PropSim Footprint (Tools -> Options -> Market Data -> Show Tick
   Replay; chart -> Data Series -> Tick Replay). Without it the CVD starts from zero when the
   chart loads instead of at the session start, and past candles are flat.
3. Right-click the chart -> **Indicators** -> **PropSim CVD** -> Add -> OK. It opens in its own
   panel below the price.

## Settings

- **1. CVD:** reset to zero at **6 PM New York** (default: the whole CME trading day, Asia and
  London included; matches PropSim Levels' VWAP start), **9:30 AM New York** (the New York
  session only) or **never**; aggressor method (Auto, as PropSim Footprint).
- **2. Divergences:** show them (on), mark on the price chart (on), swing strength (3 candles
  each side), most candles between the two swings (60), alert with sound when one is marked
  (off; live data only).
- **3. Colours:** bullish and bearish divergence. The CVD line's own colour and width are under
  **Plots**.

## Notes

- Trades are classified exactly as in PropSim Footprint (see
  [How it decides who was aggressive](#how-it-decides-who-was-aggressive)), so the CVD's change
  over a candle equals that candle's delta in the footprint strip.
- On the candle still forming, the line includes every trade except the very latest one, which
  shows on the next tick. Closed candles are exact.
- A candle belongs to the session its end time falls in (New York time, summer and winter
  time handled): the 6:00-6:05 PM candle starts the new session, the 4:55-5:00 PM one ends the
  old. Use intraday charts (minutes, seconds, ticks); on daily bars every bar would be its own
  session.

# PropSim Iceberg

Marks prices where a hidden ("iceberg") or refilling order is soaking up trades: far more
contracts traded at the best bid or offer than were ever showing there, and price held. It needs
only Level 1 (the best bid and offer and their sizes), not market depth. Only trades that
actually happened count, so orders that are shown and then pulled can't fool it.

## What it shows

- **Green line, "Hidden buyer 420 (max 12 shown)":** sellers hit the bid at that price for 420
  contracts while it never showed more than 12 at once, and the bid held. Someone is buying
  there: **support**. The label sits under the line.
- **Pink line, "Hidden seller ...":** buyers lifted the offer at that price far more than it ever
  showed, and it held: **resistance**. The label sits above the line.
- The line runs to the right while the level holds. "x2" means it was found again on a later
  visit (the contracts are added up).
- **Broken:** when price trades **4 ticks** through it, the line stops there and turns grey
  ("broken"): the hidden order was used up or pulled. Broken levels are removed after 60 minutes.
- **Readout** (bottom left): live or waiting, the normal size at the best price, how many levels
  are holding and broken.
- **Alerts** (sound and NinjaTrader's Alerts window) when a level is found and when one breaks.

A price counts when, during one visit (defaults):

- the contracts traded into it reach **3 times the most that were ever showing** there at once,
- and **4 times the normal size** at the best bid / offer (the median of the last few thousand
  quotes on this instrument), so ordinary busy prices on a deep book don't count,
- and **at least 15 contracts**,
- while it was still the best bid (offer): **price held**.

Only trades after that price's first quote count (a trade printed before its quote shows no size
to compare with). If the bid steps up and comes back within 15 seconds, the count there carries
on; if the bid dropped below the price in between, it starts again.

## Using it to decide on a trade

It is a confirmation at a level, not a signal on its own.

- **Long:** price comes down into a support you already have (lower DD band, VARIS zone, Dyn HP /
  MHP, previous low, NDOG) and a **hidden buyer** appears there: buyers are defending it. Enter
  near the level, with the stop just past where it counts as broken (more than 4 ticks through:
  if the hidden buyer breaks, the reason for the trade is gone), and target the next level. It is
  stronger when price starts lifting off the level and the footprint / CVD agree.
- **Short:** the mirror image, a **hidden seller** at a resistance you already have.
- **A break is a warning:** when a level breaks (grey line, alert), whoever was defending it has
  stopped, and price often moves fast through it. Don't hold a trade against a broken level, and
  don't buy a broken hidden buyer; a retest of it from below can be a short.
- **While in a trade:** a hidden seller appearing above you while long (or a hidden buyer below
  you while short) is a reason to take profit or tighten the stop.
- A level found away from any of your levels counts for less. On a strong trend day (for example
  after a DD band break) a hidden buyer may only slow the drop, so keep longs small there.

## Install and set up

1. Download `PropSimIceberg.cs`, put it in `Documents\NinjaTrader 8\bin\Custom\Indicators\`,
   and press **F5** in the NinjaScript Editor. Send Claude a screenshot of any errors.
2. Right-click the chart -> **Indicators** -> **PropSim Iceberg** -> Add -> OK. No Tick Replay is
   needed.
3. It starts with live data: the first 100 quote updates (a few seconds) set the normal size, then
   it watches. Levels it finds are drawn again when the chart reloads (from the log file).
4. Optional: also add it to an **NQ** chart if your feed has NQ. The bigger hidden orders tend to
   be on the full-size contract, and MNQ trades at the same prices, so an NQ level applies to MNQ.

## Settings

- **1. Detection:** traded vs most shown (3x), traded vs normal size (4x), minimum contracts (15),
  price comes back within (15 s), broken when traded through by (4 ticks).
- **2. Display:** keep unbroken levels (24 h after the last hit), keep broken levels (60 min),
  labels, readout and where it goes, line width, font size.
- **3. Alerts and log:** alert when found, alert when broken, sound file, write the log file,
  redraw levels from the log.
- **4. Colours:** hidden buyer, hidden seller, broken.

## The log: does it actually help?

Every level found, every break and each find's outcome go to
`Documents\NinjaTrader 8\PropSimIceberg\iceberg_log.csv` (one line per event, even with several
charts open). The **result** line, 30 minutes after each find, has how many ticks price went for
the level and against it within 5, 15 and 30 minutes, and whether and when it broke. A find
still waiting when the chart closes gets a **partial** line with what was known.

After a week or two of live trading, send Claude the file: it can measure how often price moved
in the level's favour before going against it, whether finds at your other levels did better,
and whether the thresholds should change.

## Notes

- **Live only.** NinjaTrader keeps no history of order-book sizes, so nothing is found on past
  candles or while NinjaTrader is closed. A level found earlier and logged is drawn again after a
  reload; if price broke it while the chart was closed, the candles show that and it is drawn
  broken.
- It can't see orders resting away from the current price (that needs market depth, Level 2).
- Some finds are many traders adding to the same price rather than one hidden order. Either way,
  buyers (or sellers) kept defending it.
- With the indicator on two charts of the same instrument you get two alerts per event; the log
  is written once.
- Levels belong to one contract month (e.g. MNQ 03-27); after the roll the old month's aren't
  drawn.

# PropSim Box (NinjaTrader 8 drawing tool)

`PropSimBox.cs`: a shaded box with a dashed line at its 50% level, the price exactly halfway between
the box's top and bottom.

## Install

1. Put `PropSimBox.cs` in `Documents\NinjaTrader 8\bin\Custom\DrawingTools\` (the
   **DrawingTools** folder).
2. Press **F5** in the NinjaScript Editor.
3. On a chart, open the drawing tools menu (the pencil on the toolbar, or right-click >
   Drawing Tools) and pick **PropSim Box**.

## Using it

- **Draw:** click one corner, then click the opposite corner. Or click and drag.
- **Resize:** click the box to select it, then drag any of its four corners. The 50% line follows.
- **Move:** drag from inside the box.
- **Look:** double-click it (or right-click > Properties): box colour and opacity, outline colour
  and width, and the 50% line's colour, width and style (dashed by default; dotted, solid and
  others too). Set a width or the opacity to 0 to hide that part. To make your look the default for
  new boxes, save it as the default template in that window.
- Defaults: grey fill at 25%, green outline, white dashed 50% line.

# PropSim Lockout (NinjaTrader 8 add-on)

`PropSimLockout.cs` is a daily loss lock. Unlike the indicators, **it acts on your orders**: when an
account's loss for the trading day reaches your limit, it closes that account's positions, cancels
its orders, and cancels any new order on that account for the next few hours. It never places an
order that opens a position.

## What it does

- **The day's loss** = closed trades (worked out from the fills, minus commissions where NinjaTrader
  reports them) plus the open position (NinjaTrader's Unrealized P&L for the account). The trading
  day starts at 6 PM New York.
- **At the limit (default $750):** a loss on closed trades locks at once. A loss that includes the
  open position has to last 1.5 seconds first, so one bad tick can't trigger it.
- **When it locks:** a pop-up says why and until when, NinjaTrader's Flatten closes the positions
  and cancels the orders, and the account stays locked for **4 hours** (default).
- **While locked:** any order placed on that account is cancelled as soon as NinjaTrader sees it,
  and any position that slips through is closed again within about 3 seconds. Flatten's own
  closing order is let through.
- **After the lock ends:** trading is allowed again, and it locks again if the account loses another
  **$375** (default) that trading day. A lock that runs past 6 PM ends as normal, and the new day
  starts with the full limit.
- **Restarts:** the lock is saved, so closing NinjaTrader or recompiling doesn't end it.
- **Which accounts:** every account except Sim101 and Playback, unless you list them. Each account
  is locked on its own loss.

## Install

1. Put `PropSimLockout.cs` in `Documents\NinjaTrader 8\bin\Custom\AddOns\` (the **AddOns** folder,
   not Indicators).
2. Press **F5** in the NinjaScript Editor, or restart NinjaTrader. It starts by itself; there's
   nothing to add to a chart.
3. Check the Output window (New > NinjaScript Output): it says *"PropSim Lockout: Started..."* and
   lists each account it found, protected or not.

## Settings

The first time it runs it creates `Documents\NinjaTrader 8\PropSimLockout\settings.txt`:

```
DailyLossLimit=750
LockHours=4
LossAfterUnlock=375
Accounts=
```

- Save the file and the change is picked up within a few seconds.
- **Stricter changes apply at once** (a lower limit, a longer lock, a smaller loss after unlock,
  more accounts). **Looser ones wait until the next 6 PM New York**, so they can't be used to get
  out of a bad day.
- `Accounts=` blank protects every account except Sim101 and Playback; or list them, separated by
  commas. An account you add is protected at once; one you take off stays protected until 6 PM.

**To see it work before relying on it,** add `Accounts=Sim101` and take a $750 loss on Sim101
(for example 10 NQ, 3.75 points against you). Sim101 locks; your other accounts keep their own
protection for today and from 6 PM only Sim101 is protected, so set `Accounts=` back to blank
(or list your real accounts) before then.

In the same folder: `log.txt` records every lock, unlock, cancelled order and fill it counted;
`status.txt` shows each account's day P&L, where it locks, and NinjaTrader's own Realized figure
next to it for comparison.

## Limits

It's a speed bump, not a wall:
- A market order can fill before the cancel reaches the exchange. The position is then closed
  within about 3 seconds, at whatever price the market gives.
- It only sees what happens in NinjaTrader: orders placed in another platform aren't blocked, and
  fills made while NinjaTrader was closed aren't counted.
- Deleting the file and recompiling (or restarting NinjaTrader) stops it.
- If NinjaTrader doesn't report commissions for your connection, they aren't counted, so the real
  loss can be a little bigger than the one it uses.

For a lock you can't undo, also ask your prop firm to set a daily loss limit on the account.
