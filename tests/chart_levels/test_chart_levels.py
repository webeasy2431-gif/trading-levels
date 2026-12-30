"""python3 -m unittest discover -s tests/chart_levels"""
import os
import sys
import unittest

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "scripts"))
import chart_levels as c


def row(day="2026-12-30", market="NQ", contract="03-27", **kw):
    r = {"trading_day": day, "market": market, "contract": contract, "dyn_hp": "", "dyn_mhp": "", "hp": "", "mhp": ""}
    r.update(kw)
    return r


def lines(days):
    return {(d["tradingDay"], d["market"]): {l["label"]: l["price"] for l in d["levels"]} for d in days}


class Days(unittest.TestCase):
    def test_evening_pair_then_930(self):
        a = row(dyn_hp="27972.5", dyn_mhp="28159.5")
        self.assertEqual(lines(c.build_days([a])), {("2026-12-30", "NQ"): {"Dynamic HP": 27972.5, "Dynamic MHP": 28159.5}})
        self.assertEqual(lines(c.build_days([a, row(hp="28001.2")])), {("2026-12-30", "NQ"): {"HP": 28001.2, "Dynamic MHP": 28159.5}})
        self.assertEqual(lines(c.build_days([a, row(hp="28001.2", mhp="28180")])), {("2026-12-30", "NQ"): {"HP": 28001.2, "MHP": 28180.0}})

    def test_last_row_with_a_number_counts(self):
        got = c.build_days([row(dyn_hp="27972.5"), row(dyn_hp="27972.54"), row(dyn_mhp="28159.43")])
        self.assertEqual(lines(got), {("2026-12-30", "NQ"): {"Dynamic HP": 27972.54, "Dynamic MHP": 28159.43}})

    def test_markets_and_days_stay_apart_and_rows_without_hp_are_left_out(self):
        got = c.build_days([row(dyn_hp="27972.5"), row(market="GC", contract="02-27", dyn_hp="3675.4"), row(day="2026-12-29"), row(day="2026-12-28", dyn_hp="28239")])
        self.assertEqual(lines(got), {("2026-12-28", "NQ"): {"Dynamic HP": 28239.0}, ("2026-12-30", "GC"): {"Dynamic HP": 3675.4}, ("2026-12-30", "NQ"): {"Dynamic HP": 27972.5}})

    def test_misreads_are_refused(self):
        for bad in (dict(dyn_hp="2797.25"), dict(dyn_hp="27,972.5"), dict(dyn_hp="abc"), dict(dyn_hp="0"),
                    dict(day="2026-12-27", dyn_hp="27972.5"), dict(day="30 Dec", dyn_hp="27972.5"), dict(contract="H27", dyn_hp="27972.5")):
            with self.assertRaises(ValueError, msg=str(bad)):
                c.build_days([row(day="2026-12-24", dyn_hp="28161"), row(**bad)])


class Ri(unittest.TestCase):
    def test_latest_per_day_in_date_order(self):
        rows = [dict(date="2026-12-30", product="NQ", ri="299.75"), dict(date="2026-12-29", product="NQ", ri="301"), dict(date="2026-12-29", product="NQ", ri="301.25")]
        self.assertEqual(c.build_ri(rows), {"NQ": [{"date": "2026-12-29", "ri": 301.25}, {"date": "2026-12-30", "ri": 299.75}]})

    def test_a_slipped_decimal_is_refused(self):
        with self.assertRaises(ValueError):
            c.build_ri([dict(date="2026-12-29", product="GC", ri="29.9"), dict(date="2026-12-30", product="GC", ri="296")])


if __name__ == "__main__":
    unittest.main()
