// The one tool Gemini sees, and the checks on what it sends.
// Limits match the app's own (FoodLog, WaterLog, TrackerRules).

export const MAX_ENTRIES = 30;

export const LOG_TOOL = {
  name: "log_entries",
  title: "Log food, water and caffeine",
  description:
    "Saves what the user ate or drank to their HealthPulse daily log. Use it whenever the user asks to log, " +
    "track or record food, water or caffeine. Put everything the user mentioned into ONE call, even a whole " +
    "day, so they only confirm once. Use one entry per food item, one per water amount and one per caffeinated " +
    'drink. Example: "log two eggs and a coffee at 8" is [{"food":"egg","count":2,"time":"08:00"},' +
    '{"caffeine_cups":1,"drink":"coffee","time":"08:00"}]. Never invent amounts, dates or times the user did not give.',
  inputSchema: {
    type: "object",
    properties: {
      entries: {
        type: "array",
        minItems: 1,
        maxItems: MAX_ENTRIES,
        description: "Everything to log. Each entry has exactly one of food, water_ounces or caffeine_cups.",
        items: {
          type: "object",
          properties: {
            food: {
              type: "string",
              description:
                'What was eaten, in the user\'s words with any rough portion, e.g. "large bowl of chili". ' +
                "Leave the number out when it goes in count.",
            },
            count: { type: "integer", description: "How many of the food, 1 to 99. Leave out for 1. Only with food." },
            water_ounces: {
              type: "integer",
              description: "Plain water in US fluid ounces. A glass is 8, a full Stanley is 40. Convert other units.",
            },
            caffeine_cups: {
              type: "integer",
              description: "Caffeinated drinks (coffee, tea, energy drink, cola). One drink is 1. Don't also log it as food.",
            },
            drink: {
              type: "string",
              description: 'What the caffeinated drink was, e.g. "americano". Only with caffeine_cups.',
            },
            time: {
              type: "string",
              description: "Local 24-hour time it was eaten or drunk, HH:MM. Leave out if the user didn't say; it means now.",
            },
            date: {
              type: "string",
              description: "Local date, YYYY-MM-DD. Leave out unless the user named another day, such as yesterday.",
            },
          },
        },
      },
    },
    required: ["entries"],
  },
  annotations: { readOnlyHint: false, destructiveHint: false, idempotentHint: false, openWorldHint: false },
};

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

/** Turns the tool's arguments into rows to store. Throws EntryError if any entry is unusable, so nothing is half saved. */
export function parseEntries(args) {
  const list = args?.entries;
  if (!Array.isArray(list) || list.length === 0) throw new EntryError("entries must list at least one thing to log.");
  if (list.length > MAX_ENTRIES) throw new EntryError(`Log at most ${MAX_ENTRIES} entries at once.`);
  return list.map((item, index) => {
    try {
      return parseEntry(item);
    } catch (error) {
      if (error instanceof EntryError) throw new EntryError(`Entry ${index + 1}: ${error.message}`);
      throw error;
    }
  });
}

function parseEntry(item) {
  if (!item || typeof item !== "object") throw new EntryError("must be an object.");
  const kinds = ["food", "water_ounces", "caffeine_cups"].filter((key) => given(item[key]));
  if (kinds.length !== 1) throw new EntryError("give exactly one of food, water_ounces or caffeine_cups.");

  const row = { kind: "", text: null, amount: 1, date: null, time: null };
  if (kinds[0] === "food") {
    const text = typeof item.food === "string" ? item.food.trim() : "";
    if (!text) throw new EntryError("food must say what was eaten.");
    if (text.length > 500) throw new EntryError("food must be under 500 characters.");
    row.kind = "food";
    row.text = text;
    if (given(item.count)) row.amount = whole(item.count, "count", 99);
  } else if (kinds[0] === "water_ounces") {
    row.kind = "water";
    row.amount = whole(item.water_ounces, "water_ounces", 400);
  } else {
    row.kind = "caffeine";
    row.amount = whole(item.caffeine_cups, "caffeine_cups", 20);
    const drink = typeof item.drink === "string" ? item.drink.trim() : "";
    if (drink.length > 500) throw new EntryError("drink must be under 500 characters.");
    row.text = drink || null;
  }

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

/** One entry in plain words, for Gemini's spoken confirmation. */
export function describe(row) {
  const what =
    row.kind === "food"
      ? row.amount > 1 ? `${row.amount} × ${row.text}` : row.text
      : row.kind === "water"
        ? `${row.amount} oz of water`
        : `${row.amount} caffeinated drink${row.amount === 1 ? "" : "s"}${row.text ? ` (${row.text})` : ""}`;
  return what + (row.time ? ` at ${row.time}` : "") + (row.date ? ` on ${row.date}` : "");
}
