const escapeHtml = (text) =>
  String(text).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);

/** An HTML response that can't be framed, cached or scripted. */
function page(title, body, status = 200, head = "") {
  const html = `<!doctype html><html lang="en"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1"><title>${escapeHtml(title)}</title>${head}
<style>
body{font:16px/1.5 system-ui,sans-serif;background:#f3f4f6;color:#1f2937;margin:0;padding:24px}
main{max-width:26rem;margin:8vh auto 0;background:#fff;border-radius:12px;padding:24px;box-shadow:0 1px 3px #0002}
h1{font-size:1.25rem;margin:0 0 12px;color:#0f766e}
input,button{font:inherit;width:100%;box-sizing:border-box;padding:12px;border-radius:8px;margin-top:8px}
input{border:1px solid #6b7280}button{border:0;background:#0f766e;color:#fff;font-weight:600;margin-top:16px}
code{word-break:break-all;background:#f3f4f6;padding:2px 6px;border-radius:4px}.error{color:#b91c1c}
</style></head><body><main><h1>${escapeHtml(title)}</h1>${body}</main></body></html>`;
  return new Response(html, {
    status,
    headers: {
      "Content-Type": "text/html; charset=utf-8",
      "Cache-Control": "no-store",
      "Referrer-Policy": "no-referrer",
      "X-Frame-Options": "DENY",
      // No form-action here on purpose: Chrome applies it to every redirect after a form is sent,
      // and Google's sign-in relay hops between its own sites, so the connection would silently stop.
      "Content-Security-Policy": "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'",
    },
  });
}

export const messagePage = (title, text, status = 200) => page(title, `<p>${escapeHtml(text)}</p>`, status);

export const setupPage = (suggestedKey, tooShort) =>
  page(
    "Almost ready",
    `<p>${tooShort
      ? "This server has a <code>LOG_KEY</code>, but it's shorter than 16 characters. Here is a fresh random one:"
      : "This server can't see a <code>LOG_KEY</code> yet, and needs one before it will accept anything. Here is a fresh random one:"}</p>
<p><code>${escapeHtml(suggestedKey)}</code></p>
<p>In Cloudflare, open this Worker's Settings, then Variables and Secrets. Add a <b>Secret</b> named
<code>LOG_KEY</code> with that value and deploy. The variables under Build are a different list, which this server
can't see. Save a copy of the key first: Cloudflare won't show it again, and Gemini and HealthPulse both ask for it.</p>`,
  );

/** The page where the owner types the key to let Gemini in. */
export function approvePage(fields, error = "") {
  const hidden = Object.entries(fields)
    .map(([name, value]) => `<input type="hidden" name="${escapeHtml(name)}" value="${escapeHtml(value)}">`)
    .join("");
  return page(
    "Connect Gemini to HealthPulse",
    `<p>Gemini will be able to add food, drinks, preventatives and Jublia to your log. It can't read anything back.</p>
<p>Only continue if you just started this from your own Gemini settings.</p>
${error ? `<p class="error" role="alert">${escapeHtml(error)}</p>` : ""}
<form method="post" action="/authorize">${hidden}
<label for="key">Your HealthPulse key</label>
<input id="key" name="key" type="password" autocomplete="current-password" required autofocus>
<button>Connect</button></form>`,
    error ? 403 : 200,
  );
}

/** Moves on to Google with a page instead of a 302, which survives browsers' form-redirect checks. */
export const continuePage = (url) =>
  page(
    "Connected",
    `<p>Returning to Gemini… <a href="${escapeHtml(url)}">Continue</a> if nothing happens.</p>`,
    200,
    `<meta http-equiv="refresh" content="0;url=${escapeHtml(url)}">`,
  );
