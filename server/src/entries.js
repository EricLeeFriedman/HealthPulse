// The actions Gemini sees, and the checks on what it sends.
// Limits match the app's own (FoodLog, WaterLog, TrackerRules).

export const MAX_ENTRIES = 30;

/** Stored kinds the first app version (1.0.67) understands. Newer kinds wait until the phone has a newer one. */
export const FIRST_KINDS = ["food", "water", "caffeine"];

const PREVENTATIVES = { riboflavin: "riboflavin", b_complex: "B complex", coq10: "CoQ10", magnesium: "magnesium" };

const APP =
  "HealthPulse is the user's own health log. Speech may write it as \"Health Pulse\", \"health pulse\" or \"Healthpulse\"; it's the same app. ";

const TIME = {
  type: "string",
  description: "Local 24-hour time, HH:MM. Leave out if the user didn't say; it means now.",
};
const DATE = {
  type: "string",
  description: "Local date, YYYY-MM-DD. Leave out unless the user named another day, such as yesterday.",
};
// Everything here only adds to the log.
const annotations = { readOnlyHint: false, destructiveHint: false, idempotentHint: false, openWorldHint: false };

export const TOOLS = [
  {
    name: "log_food_and_drinks",
    title: "Log food and drinks in Health Pulse",
    description:
      APP +
      "Use this whenever the user asks to log, track or record something they ate or drank, including water, coffee and " +
      "alcohol. Put everything they mentioned into ONE call, even a whole day, so they only confirm once. Use one item " +
      "per food or drink. Work out for yourself whether a drink has caffeine or alcohol; don't ask. Never invent amounts, " +
      'dates or times the user did not give. Example: "log two eggs, an americano and a glass of water at 9" is ' +
      '[{"type":"food","name":"egg","count":2,"time":"09:00"},' +
      '{"type":"drink","name":"americano","has_caffeine":true,"has_alcohol":false,"time":"09:00"},' +
      '{"type":"water","water_ounces":8,"time":"09:00"}].',
    inputSchema: {
      type: "object",
      properties: {
        items: {
          type: "array",
          minItems: 1,
          maxItems: MAX_ENTRIES,
          description: "Everything the user ate or drank.",
          items: {
            type: "object",
            properties: {
              type: {
                type: "string",
                enum: ["food", "drink", "water"],
                description: "Plain or sparkling water is water. Smoothies, protein shakes and soup are food. Any other drink is drink.",
              },
              name: {
                type: "string",
                description:
                  'What it was, in the user\'s words with any rough portion, e.g. "large bowl of chili" or "americano". ' +
                  "Leave the number out when it goes in count. Required for food and drink.",
              },
              count: { type: "integer", description: "How many, 1 to 99 (drinks 1 to 20). Leave out for 1." },
              has_caffeine: {
                type: "boolean",
                description: "Required for drink. True for coffee, tea, cola, energy drinks and the like; false for decaf and herbal tea.",
              },
              has_alcohol: {
                type: "boolean",
                description: "Required for drink. True for beer, wine, spirits and cocktails; false for non-alcoholic versions.",
              },
              water_ounces: {
                type: "integer",
                description: "Required for water, in US fluid ounces. A glass is 8, a full Stanley is 40. Convert other units.",
              },
              time: TIME,
              date: DATE,
            },
            required: ["type"],
          },
        },
      },
      required: ["items"],
    },
    annotations,
  },
  {
    name: "log_preventatives",
    title: "Log preventatives in Health Pulse",
    description:
      APP +
      "Use this when the user says they took their preventatives (also called preventives, supplements or vitamins). The four " +
      "are riboflavin (B2), B complex, CoQ10 and magnesium. \"I took my preventatives\" or \"all four\" means all of them: " +
      "leave taken out.",
    inputSchema: {
      type: "object",
      properties: {
        taken: {
          type: "array",
          items: { type: "string", enum: Object.keys(PREVENTATIVES) },
          description: "Which ones, only if the user took some but not all. Leave out for all four.",
        },
        date: DATE,
      },
    },
    annotations: { ...annotations, idempotentHint: true },
  },
  {
    name: "log_jublia",
    title: "Log Jublia in Health Pulse",
    description:
      APP +
      'Use this when the user says they applied or put on their Jublia, a daily nail treatment. Speech may write it as ' +
      '"Jublaya", "jubilee a" or "Julia".',
    inputSchema: { type: "object", properties: { date: DATE } },
    annotations: { ...annotations, idempotentHint: true },
  },
];

/** A problem with what Gemini sent, worded so it can fix the call. */
export class EntryError extends Error {}

function whole(value, name, max) {
  const number = typeof value === "string" && value.trim() ? Number(value) : value;
  const rounded = typeof number === "number" ? Math.round(number) : NaN;
  if (!(rounded >= 1 && rounded <= max)) throw new EntryError(`${name} must be a whole number from 1 to ${max}.`);
  return rounded;
}

function realDate(text) {
  if (typeof text !== "string" || !/^\d{4}-\d{2}-\d{2}$/.test(text)) return false;
  const date = new Date(`${text}T00:00:00Z`);
  return !Number.isNaN(date.getTime()) && date.toISOString().startsWith(text);
}

const given = (value) => value !== undefined && value !== null && value !== "";

function label(value, name) {
  const text = typeof value === "string" ? value.trim() : "";
  if (!text) throw new EntryError(`${name} must say what it was.`);
  if (text.length > 500) throw new EntryError(`${name} must be under 500 characters.`);
  return text;
}

function flag(value, name) {
  if (value === true || value === "true") return true;
  if (value === false || value === "false") return false;
  throw new EntryError(`${name} must be true or false for a drink.`);
}

/** A row to store, with the date and time checked. */
function makeRow(kind, text, amount, item) {
  const row = { kind, text, amount, date: null, time: null };
  if (given(item.time)) {
    if (typeof item.time !== "string" || !/^([01]?\d|2[0-3]):[0-5]\d$/.test(item.time))
      throw new EntryError("time must be 24-hour HH:MM.");
    row.time = item.time.padStart(5, "0");
  }
  if (given(item.date)) {
    if (!realDate(item.date)) throw new EntryError("date must be a real date, YYYY-MM-DD.");
    row.date = item.date;
  }
  return row;
}

/** Checks a list one by one. Any unusable item throws, so nothing is half saved. */
function parseList(list, name, parse) {
  if (!Array.isArray(list) || list.length === 0) throw new EntryError(`${name} must list at least one thing to log.`);
  if (list.length > MAX_ENTRIES) throw new EntryError(`Log at most ${MAX_ENTRIES} things at once.`);
  return list.map((item, index) => {
    try {
      if (!item || typeof item !== "object") throw new EntryError("must be an object.");
      return parse(item);
    } catch (error) {
      if (error instanceof EntryError) throw new EntryError(`Item ${index + 1}: ${error.message}`);
      throw error;
    }
  });
}

function parseItem(item) {
  switch (item.type) {
    case "food":
      return makeRow("food", label(item.name, "name"), given(item.count) ? whole(item.count, "count", 99) : 1, item);
    case "water":
      return makeRow("water", null, whole(item.water_ounces, "water_ounces", 400), item);
    case "drink": {
      const caffeine = flag(item.has_caffeine, "has_caffeine");
      const alcohol = flag(item.has_alcohol, "has_alcohol");
      const kind = caffeine ? (alcohol ? "caffeine_alcohol" : "caffeine") : alcohol ? "alcohol" : "drink";
      return makeRow(kind, label(item.name, "name"), given(item.count) ? whole(item.count, "count", 20) : 1, item);
    }
    default:
      throw new EntryError("type must be food, drink or water.");
  }
}

/** The first version's action. Gemini keeps using it until its connection to this server is refreshed. */
function parseFirstVersion(item) {
  const kinds = ["food", "water_ounces", "caffeine_cups"].filter((key) => given(item[key]));
  if (kinds.length !== 1) throw new EntryError("give exactly one of food, water_ounces or caffeine_cups.");
  if (kinds[0] === "food")
    return makeRow("food", label(item.food, "food"), given(item.count) ? whole(item.count, "count", 99) : 1, item);
  if (kinds[0] === "water_ounces") return makeRow("water", null, whole(item.water_ounces, "water_ounces", 400), item);
  return makeRow("caffeine", given(item.drink) ? label(item.drink, "drink") : null, whole(item.caffeine_cups, "caffeine_cups", 20), item);
}

function parsePreventatives(args) {
  const all = Object.keys(PREVENTATIVES);
  let taken = all;
  if (given(args.taken)) {
    if (!Array.isArray(args.taken) || args.taken.some((name) => !all.includes(name)))
      throw new EntryError(`taken can only list ${all.join(", ")}.`);
    if (args.taken.length > 0) taken = all.filter((name) => args.taken.includes(name));
  }
  return makeRow("preventatives", taken.join(","), taken.length, { date: args.date });
}

/** Turns a call into rows to store, or null if there's no such action. Throws EntryError when the arguments are unusable. */
export function parseCall(name, args) {
  args = args && typeof args === "object" ? args : {};
  switch (name) {
    case "log_food_and_drinks":
      return parseList(args.items, "items", parseItem);
    case "log_preventatives":
      return [parsePreventatives(args)];
    case "log_jublia":
      return [makeRow("jublia", null, 1, { date: args.date })];
    case "log_entries":
      return parseList(args.entries, "entries", parseFirstVersion);
    default:
      return null;
  }
}

/** One entry in plain words, for Gemini's spoken confirmation. */
export function describe(row) {
  const named = row.amount > 1 ? `${row.amount} × ${row.text}` : row.text;
  const what = {
    food: () => named,
    drink: () => `${named} (no caffeine or alcohol)`,
    caffeine: () => (row.text ? `${named} (caffeine)` : `${row.amount} caffeinated drink${row.amount === 1 ? "" : "s"}`),
    alcohol: () => `${named} (alcohol)`,
    caffeine_alcohol: () => `${named} (caffeine and alcohol)`,
    water: () => `${row.amount} oz of water`,
    preventatives: () =>
      row.amount === Object.keys(PREVENTATIVES).length
        ? "all 4 preventatives taken"
        : `${row.text.split(",").map((key) => PREVENTATIVES[key]).join(", ")} taken`,
    jublia: () => "Jublia applied",
  }[row.kind]();
  return what + (row.time ? ` at ${row.time}` : "") + (row.date ? ` on ${row.date}` : "");
}
