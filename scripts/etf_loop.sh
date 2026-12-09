#!/usr/bin/env bash
# Runs scripts/etf_pivots.py now and then every half hour until 4:20 PM New York on weekdays
# (once, outside those hours), saving etf/latest.json each time its levels change. Used by
# .github/workflows/etf-pivots.yml, because GitHub's scheduled runs are often hours late.
# A GitHub job may run at most 6 hours, so after 5 hours it starts the next run and stops.
set -u

STOP_AT=$((16 * 60 + 20))     # 4:20 PM New York, in minutes: the last update is after the close
EVERY=30                      # minutes between updates
HANDOVER=$((5 * 3600))        # seconds before starting the next run

ny_minutes() { echo $((10#$(TZ=America/New_York date +%H) * 60 + 10#$(TZ=America/New_York date +%M))); }
ny_weekday() { TZ=America/New_York date +%u; }    # 1 = Monday ... 7 = Sunday

save() {
  # The new file is always the newest (etf_pivots.py never reads the old one), so each try starts
  # from the latest commit on GitHub and adds it there. "reset --mixed" moves the branch without
  # touching the files on disk, so a run checked out before someone else's push can't conflict.
  for i in 1 2 3; do
    if git fetch -q origin "${GITHUB_REF_NAME}" && git reset -q --mixed FETCH_HEAD; then
      git add etf/
      if git diff --cached --quiet; then echo "No changes"; return; fi
      # Only the time it was made changed (after the close, or a market holiday): nothing to save.
      if [ -z "$(git diff --cached -U0 etf/ | grep '^[+-] ' | grep -v '"generatedAt"')" ]; then
        git reset -q etf/ && git checkout -q -- etf/
        echo "Levels unchanged"
        return
      fi
      git commit -q -m "ETF pivots $(date -u +%Y-%m-%dT%H:%MZ)" &&
        git push -q origin "HEAD:${GITHUB_REF_NAME}" && return
    fi
    sleep $((i * 10))
  done
  echo "::warning::could not push this update"
}

git config user.name "github-actions[bot]"
git config user.email "41898282+github-actions[bot]@users.noreply.github.com"
started=$(date +%s)
while true; do
  if python scripts/etf_pivots.py; then save; else echo "::warning::update failed; trying again next time"; fi
  now=$(ny_minutes)
  if [ "$(ny_weekday)" -gt 5 ] || [ "$now" -lt $((8 * 60)) ] || [ "$now" -ge "$STOP_AT" ]; then
    echo "Outside New York hours: done for today"
    exit 0
  fi
  if [ $(($(date +%s) - started)) -ge "$HANDOVER" ]; then
    gh workflow run etf-pivots.yml --ref "${GITHUB_REF_NAME}" && echo "Started the next run"
    exit 0
  fi
  wait=$EVERY
  if [ $((STOP_AT - now)) -lt "$wait" ]; then wait=$((STOP_AT - now)); fi
  sleep $((wait * 60))
done
