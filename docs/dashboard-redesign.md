# Dashboard layout and upgrade notes

The redesigned layout opens by default on desktop and mobile. Devices with a saved preference keep it. Use Settings → Use the previous layout to switch back, or Settings → Try the new layout to return to the redesign. A link ending in `?ui=contrast` or `?ui=classic` selects a preview for that tab, including navigation and refresh. Choosing in Settings clears the tab override. The layout choice does not delete or restore records.

## Boundaries

- The React routes use the same API, query cache, timer service, offline writes, Writing storage, Practise Hub mappings and Ghostie confirmation flow. Keep the existing service worker and install origin during an upgrade.
- Today reads planned tasks, daily checks, pinned hour targets and pinned skill goals. Task Focus uses a tab stopwatch without crediting habit minutes. Habit Focus uses the persistent habit timer. The compact strip allows navigation while timing.
- The short follow-up list reads eligible Slack and Gmail open questions. Choosing Today creates a planned task. Undo checks the expected linked task and its saved state. Do not send replies or generate tasks automatically. A separate external sweep needs to populate the existing source contract to appear here.
- The goal editor previews the actual selected sources and period. Goal kinds have separate identifiers and detail routes. The app still computes minutes and XP. Do not import demo values, infer new habit links or add cross-source credit.
- Preserve the deployed API's `weeklyMinutes` boundary, which includes the same weekday one week ago. The UI's “in 7 days” value uses `sevenDayMinutes`, covering today and the six preceding local dates. Both respect the goal's start and sources. The editor uses the same seven-date window. The separate pace and lifetime calculations are unchanged.
- Existing routes including `/ghostie/writing`, `/settings/connect`, `/day` and `/tasks` remain available. Existing live-only actions and settings are reachable beyond the static examples.

## Upgrade and verification

1. Reconcile this branch with the exact deployment base, especially concurrent Writing and Practise Hub changes. Capture a verified backup and compare two authorised, isolated copies before release. Disable schedulers and real providers during the comparison. The read-only Settings export can verify the user's exported history but excludes credentials, provider records and audit rows. For full recovery coverage follow [the database restore instructions](../tools/db/README.md) and check the actual backup artifact exists.
2. Keep migrations `20261221222943_AddContrastGoalPinsAndPromotions` and `20261222022408_PreservePromotionUndoState` together. They add HourGoalPins and OpenQuestionPromotions and four nullable undo fields on the latter. Migration startup applies regardless of layout preference. Never seed a populated database.
3. From web run `npm run build`, `npm run lint` and `node --test tests/*.test.mjs`. From the repository root run `dotnet test api/PersonalDashboard.Api.Tests`. Use a disposable PostgreSQL server for PD_V2_TEST_PG. Confirm no skipped cases and no pending model changes.
4. Compare stored records, exported totals, relationships, derived scores and existing routes. Check duplicate writes, offline recovery, installed updates and device-specific interaction before widening access. Review the visual differences with the owner.
5. Roll back via the layout switch or a compatible earlier binary. Leave both migrations, unsent operations, existing identifiers, browser storage and intervening writes intact. An older binary cannot display hour pins. Never run Down to switch layouts. Stop rollout and reconcile discrepancies before making further changes.
