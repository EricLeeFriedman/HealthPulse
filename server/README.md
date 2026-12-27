# HealthPulse log server

Lets the Gemini app add food, water and caffeine to HealthPulse. Gemini sends entries here over MCP, and the app picks them up when it opens (and before the nightly export). Picked-up entries are deleted from the server.

It runs on Cloudflare's free Workers plan: one Worker and one SQLite-backed Durable Object.

## Set it up

1. **Deploy it.** In the [Cloudflare dashboard](https://dash.cloudflare.com), go to Workers & Pages, choose to create a Worker by importing a GitHub repository, and pick this one. Name it `healthpulse-log`, set the root directory to `/server` (the form may call it **Path**, under Advanced settings), leave the build command empty, and deploy. Later changes merged to `main` deploy on their own.
2. **Give it a key.** Open the Worker's address (`https://healthpulse-log.<your name>.workers.dev`). It shows a random key. In the Worker's Settings, under Variables and Secrets, add it as a **Secret** named `LOG_KEY` and deploy. The variables under Build are a different list that the server can't see. Save a copy of the key first, because Cloudflare won't show it again. When it worked, the address says "Running".
3. **Connect Gemini.** On a computer, at [gemini.google.com](https://gemini.google.com), open **Customize** in the left sidebar (or Settings, then Connected Apps) and add a custom app with the address `https://healthpulse-log.<your name>.workers.dev/mcp`. Leave the client ID and client secret empty; the key doesn't go there. When the HealthPulse page opens, type the key.
4. **Connect the phone.** In HealthPulse, on the Health tab under **Gemini logging**, enter the same address and key.

Then tell Gemini, for example, "Log two eggs and a coffee in HealthPulse." Food and drinks show by name in the day's food log, and caffeine and water also count toward the day's totals.

Gemini custom apps need a personal Google account in the US, age 18 or over, with Gemini history turned on. Gemini asks for confirmation before it saves.

## Who can reach it

- The address is public, but everything except the sign-in pages needs a token or the key.
- Gemini gets a token only after the key is typed, and only Google's sign-in relay can receive it. It can add entries and nothing else.
- The app uses the key itself, to read and remove waiting entries.
- To cut everyone off, change `LOG_KEY`. Then reconnect Gemini and the phone.

## Develop

`node --test` runs the tests (Node 22 or later, nothing to install). If the tool's inputs change, remove and re-add the custom app in Gemini so it reads them again.
