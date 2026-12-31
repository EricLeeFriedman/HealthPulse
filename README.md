# HealthPulse

A personal Android app (.NET MAUI) that:

1. **Logs migraines**: start/end, peak pain 0–10, aura and symptoms, triptan taken plus time and 2-hour relief, other meds, possible triggers, notes. A one-tap "Took triptan now" / "It's over" card covers attacks in progress.
2. **Reads Android Health Connect**: sleep, steps, heart rate (avg/min/max), resting heart rate, HRV (RMSSD), exercise sessions, weight. Pixel Watch data comes in through the Fitbit app's Health Connect sync.
3. **Daily check-in** (Today tab): caffeine cups and time of the last one, water in ounces against an 80 oz target (one-tap Glass 8 oz, ¼, ½ and full 40 oz Stanley buttons, any other amount typed in, Undo; days logged as glasses before still count 8 oz each), first meal time, alcohol, stress 1 to 5, the four migraine supplements (magnesium has a checkbox each for morning, afternoon and evening, CoQ10 for morning and evening; in the export `magnesium` and `coQ10` are true once all their doses are taken, next to one value per dose), a food log (time, what you ate in your own words, how many with − and + (starts at 1; tapping a frequent food again adds one more, and each logged entry has its own − and + to change it later; protein scales by the count), plus optional extras for meals without exact measurements: a rough portion such as small, medium or large bowl, cup, fist, palm, handful or plate; ingredient chips to tick, with your own additions remembered, tucked under a tap-to-open **▸ What's in it** header that shows how many are ticked; and a photo, taken or chosen; frequent foods remember their portion and ingredients, and a protein estimate fills the day's protein total), a protein estimate against the 120 to 150 g target, the Sunday mobility checkbox (**ⓘ Steps** lists the seven moves; tap any move for a plain-language how-to and a link to photos of it from ACE, Cleveland Clinic, Human Kinetics or Hinge Health, the same list shown when logging a mobility session), and a daily **Applied Jublia** checkbox (its own item, separate from the migraine supplements; it's in the export as `jubliaApplied` and in the daily reminders until it's ticked). Shows today's planned session and barometric pressure. **⇄ Alternatives or swap a day** offers backups that still count as the session: treadmill, stationary bike, stairs or a brisk indoor walk on run days (same intervals as the plan), a body-weight or short version on strength days, or a swap with another day of the same week (undoable).
4. **Fitness** tab: workouts recorded on the watch (runs, strength training, stretching or yoga) are imported from Health Connect automatically and matched to the plan's sessions; plain walks are skipped. Sets, reps and weights can optionally be added to any of them. On a run day, indoor cardio from the watch (treadmill, stationary bike, stairs, elliptical, rowing) counts as the run. It logs workouts against the 12-week plan (Mon Strength A, Tue Run, Wed Strength B, Thu Run, Fri Strength C, Sat off, Sun mobility) with weight, reps and effort for each set (reps left in the tank, 0 to 3+). Each exercise shows what to do today using double progression: once every set reaches the top of the week's rep range with 2 or more reps left, it says go up (about 5 lb per dumbbell, 10 lb on the goblet squat once it's 30 lb or more) and pre-fills the new weight; two sessions short of the range drops a step, body-weight moves add reps and planks add seconds. A **Lifting progress** card lists every exercise's weight change, what's next and anything stuck for 3+ sessions. It counts sessions done out of 6 each week, and logs weekly waist and weight, monthly progress photos (kept on the phone only) and the monthly toe-touch, push-up and plank test.
5. **Weather**: hourly sea-level pressure, temperature and humidity from [Open-Meteo](https://open-meteo.com) (free, no key) for the phone's city-level location, summarized per day with the day-over-day change and the biggest 6-hour drop.
6. **Exports to Google Drive**: after you tap **Sign in with Google**, the app writes the last 90 days to `My Drive/HealthPulse/healthpulse-export.json` every night at 11:45 PM, when you open it (at most every 3 hours), after each migraine change, or when you tap "Export now". Meal photos are copied to `My Drive/HealthPulse/meal-photos/` with the export (each one once, resized to at most 1600 px), so tools reading the export can look at them. Recent app errors are included in the export so problems can be diagnosed remotely.

7. **Logs by voice through Gemini** (optional): tell Gemini what you ate or drank, that you took your preventatives, or that you applied Jublia, and HealthPulse adds it to the day's log. Drinks count toward caffeine or alcohol by themselves and are listed by name in the food log. It shows up the next time it opens or at the nightly export. It needs a small server of your own on Cloudflare's free plan; [server/README.md](server/README.md) has the setup.

No health data is stored in this repository. Everything stays on the phone and in your Drive file, apart from Gemini entries waiting on your own log server to be picked up.

## Install

Each push to `main` builds an APK in GitHub Actions and publishes it as a [release](../../releases/latest).

1. On your phone, open the latest release and download `HealthPulse-1.0.N.apk`.
2. Open it and allow "install unknown apps" for your browser when asked.
3. Open HealthPulse → **Health** tab → **Connect** and allow all data types.
4. In the Fitbit app, turn on Health Connect sync (Profile/You → Settings → Health Connect) so Pixel Watch data flows in.
5. **Health** tab → **Choose export file** → pick **Drive** in the picker → save `healthpulse-export.json`.

Updates install over the old version as long as the `ANDROID_KEYSTORE_BASE64` and `ANDROID_KEYSTORE_PASSWORD` Actions secrets stay the same.

### Google Play (internal testing)

Each release also has `HealthPulse-1.0.N.aab`, the bundle for Google Play. Once Play is connected, each push to `main` also publishes it to **Test and release → Testing → Internal testing**. Play needs the same app signing key as the APK, or neither can update the other.

To connect Play (once):

1. In [Google Cloud Shell](https://shell.cloud.google.com), run `curl -fsSL https://raw.githubusercontent.com/EricLeeFriedman/HealthPulse/main/tools/play-setup.sh | bash`. It makes a robot account that only this repo's `main` branch can use, with no key to store.
2. In Play Console under **Users and permissions**, invite the robot account's email with the **Release apps to testing tracks** permission for Health Pulse.
3. Put the two values it prints in the `play` job in `.github/workflows/build.yml`.

Until the app passes its first Play review, Play may only accept uploads as drafts. The run then shows a warning, and you roll the release out yourself in Play Console.

On Android 14 and newer, reminders and the nightly export can run late until you turn on **Settings → Apps → Special app access → Alarms & reminders → Health Pulse**.

## Moving to a new phone

Everything you log lives on the phone, and the Drive export is the backup. To bring it to a new phone:

1. Install HealthPulse on the new phone (step 1 above) and connect Health Connect.
2. **Health** tab → **Sign in with Google** with the same account. Before its first export, the app finds the old phone's `healthpulse-export.json` and offers to restore it. Tap **Restore**.
3. Or, any time: **Restore history from an export…** and pick **My Drive export** or a saved export file.

Restoring brings back check-ins, meals (with their photos from Drive), workouts with sets, migraines, waist and weight, fitness tests, weather and day swaps from the export's last 90 days. It only adds: anything already on the new phone stays, and restoring twice adds nothing. Sleep, steps and heart rate come back from Health Connect, not the export. Progress photos never leave the phone, so copy them yourself if you want them.

## Google Cloud setup (one time)

Google sign-in needs an OAuth client in a Google Cloud project owned by the Drive account:

1. Create a project and enable the **Google Drive API**.
2. OAuth consent screen: External, then **Publish app** (In production) so sign-in doesn't expire every 7 days. Only the non-sensitive `drive.file` scope is used, so no Google review is needed.
3. Create an OAuth client of type **Android** with package `com.ericfriedman.healthpulse` and the SHA-1 of the release signing key.

## Export format

`healthpulse-export.json` has a `days` array (one row per date: sleep, steps, heart rate, HRV, exercise, weight, whether a migraine happened and its peak pain, the planned and logged sessions, the `checkIn`, `meals`, `weather` and any waist or weight logged; each meal has its text, its `count` (1 unless more were logged; `proteinGrams` is for the whole entry, with `proteinGramsEach` when the count is over 1) and, when given, `portion` with its `portionSize`, `ingredients`, and `photo`, the path of its photo under `My Drive/HealthPulse/meal-photos/`), a `weeks` array (sessions done out of 6), and `migraines`, `workouts` (with sets, each with `rir` reps in reserve when rated, and `volumeLbs`), `strength` (per exercise: weight and estimated one-rep max over time, every session's reps and effort, and the `next` recommendation with its reason; `strength.rule` explains the rule), `measurements` (photo counts only) and `fitnessTests` arrays. Times are local.

## Development

- App: `HealthPulse.csproj` (net10.0-android, min Android 8.0).
- Tests: `dotnet test tests/HealthPulse.Tests` runs the platform-neutral code (storage, workout plan, check-in rules, weather parsing, export) without MAUI.
- Gemini log server: `server/`, plain JavaScript with no packages to install. `node --test` in that folder runs its tests.
- Health Connect code lives in `Platforms/Android/`.
