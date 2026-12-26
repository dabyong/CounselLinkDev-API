namespace CounselLink.Erp.Portal;

internal static class PortalHarness
{
    internal static IResult Page(HttpContext context)
    {
        context.Response.Headers.ContentSecurityPolicy="default-src 'none'; script-src 'self'; connect-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
        return Results.Content("""
            <!doctype html><html lang="en"><meta charset="utf-8"><title>CounselLink Guidance</title>
            <h1>CounselLink Guidance</h1>
            <form id="login" method="post" action="/guidance/auth/start">
              <input type="hidden" name="__RequestVerificationToken">
              <label><input type="checkbox" name="rememberMe" value="true"> Stay signed in</label>
              <button type="submit" disabled>Sign in</button>
            </form>
            <button id="logout" type="button" hidden>Sign out</button>
            <output aria-live="polite" id="guidance-status"></output>
            <script src="/guidance/harness.js" defer></script>
            </html>
            ""","text/html; charset=utf-8");
    }

    internal static IResult Script() => Results.Content("""
        const form = document.querySelector('#login');
        const status = document.querySelector('#guidance-status');
        const logout = document.querySelector('#logout');
        let antiForgery;

        async function openGuidance() {
          const response = await fetch('/guidance/auth/bootstrap');
          if (response.ok) {
            const data = await response.json();
            antiForgery = data.csrfToken;
            form.hidden = true;
            logout.hidden = false;
            status.textContent = `${data.user.displayName} · ${data.guidance.mode}`;
            return;
          }
          const token = await fetch('/guidance/auth/csrf');
          if (!token.ok) throw new Error('Session unavailable');
          form.elements.__RequestVerificationToken.value = (await token.json()).csrfToken;
          form.querySelector('button').disabled = false;
        }

        let lastActivity = 0;
        document.addEventListener('pointerdown', (event) => {
          if (!event.isTrusted || event.target === logout || !antiForgery || Date.now() - lastActivity < 60000) return;
          lastActivity = Date.now();
          fetch('/guidance/auth/activity', {method:'POST', headers:{'X-CSRF-Token':antiForgery}}).catch(() => {});
        });
        logout.addEventListener('click', async () => {
          const response = await fetch('/guidance/auth/logout', {method:'POST', headers:{'X-CSRF-Token':antiForgery}});
          antiForgery = undefined;
          logout.hidden = true;
          if (response.ok) location.replace('/guidance/');
          else status.textContent = 'Signed out locally. Revocation is awaiting confirmation.';
        });
        openGuidance().catch(() => {status.textContent = 'Guidance is unavailable.';});
        ""","application/javascript; charset=utf-8");
}
