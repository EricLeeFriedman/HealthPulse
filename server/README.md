# HealthPulse log server

Lets Gemini add food, drinks, preventatives and Jublia to HealthPulse. Gemini sends entries here over MCP, and the app picks them up when it opens (and before the nightly export). Picked-up entries are deleted from the server.

It runs on Cloudflare's free Workers plan: one Worker and one SQLite-backed Durable Object.

## Set it up

1. **Deploy it.** In the [Cloudflare dashboard](https://dash.cloudflare.com), go to Workers & Pages, choose to create a Worker by importing a GitHub repository, and pick this one. Name it `healthpulse-log`, set the root directory to `/server` (the form may call it **Path**, under Advanced settings), leave the build command empty, and deploy. Later changes merged to `main` deploy on their own.
2. **Give it a key.** Open the Worker's address (`https://healthpulse-log.<your name>.workers.dev`). It shows a random key. In the Worker's Settings, under Variables and Secrets, add it as a **Secret** named `LOG_KEY` and deploy. The variables under Build are a different list that the server can't see. Save a copy of the key first, because Cloudflare won't show it again. When it worked, the address says "Running".
3. **Connect Gemini.** On a computer, at [gemini.google.com](https://gemini.google.com), open **Customize** in the left sidebar (or Settings, then Connected Apps) and add a custom app with the address `https://healthpulse-log.<your name>.workers.dev/mcp`. Leave the client ID and client secret empty; the key doesn't go there. When the HealthPulse page opens, type the key.
4. **Connect the phone.** In HealthPulse, on the Health tab under **Gemini logging**, enter the same address and key. Until you do, entries wait on the server, and both the Today screen and Gemini say so.

Lost the key? Save a new one somewhere first (at least 16 characters, no spaces), replace `LOG_KEY` with it, then repeat steps 3 and 4. Entries still waiting are kept.

Then tell Gemini, for example, "Log two eggs and a coffee in HealthPulse." 

| Say something like | Action | What it does in the app |
| --- | --- | --- |
| "Log two eggs and an americano at 9" | `log_food_and_drinks` | Lists each by name in the food log. Gemini works out whether a drink has caffeine or alcohol, and those and water count toward the day's totals. |
| "I took all my preventatives" | `log_preventatives` | Ticks riboflavin, B complex, CoQ10 and magnesium, or only the ones named. CoQ10 and magnesium tick the dose for the time of day you say it (morning before noon, evening from 5 PM; CoQ10 has no afternoon dose, so then it's the morning one), or every dose when it's about an earlier day. |
| "I applied my Jublia" | `log_jublia` | Ticks Applied Jublia. |

Any of these can be for another day, such as yesterday.

Gemini custom apps need a personal Google account in the US, age 18 or over, with Gemini history turned on. Gemini asks for confirmation before it saves.

## Who can reach it

- The address is public, but everything except the sign-in pages needs a token or the key.
- Gemini gets a token only after the key is typed, and only Google's sign-in relay can receive it. It can add entries and nothing else.
- The app uses the key itself, to read and remove waiting entries.
- To cut everyone off, change `LOG_KEY`. Then reconnect Gemini and the phone.

## Develop

`node --test` runs the tests (Node 22 or later, nothing to install). If the actions change, remove and re-add the custom app in Gemini so it reads them again. Older actions keep working until then.
