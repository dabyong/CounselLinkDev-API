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
        let epoch;
        const invalidateOtherTabs = () => {
          try { localStorage.setItem('cl-guidance-invalidation', String(Date.now()) + ':' + Math.random()); } catch (_) {}
        };
        form.addEventListener('submit', invalidateOtherTabs);
        const headers = () => ({'X-CSRF-Token':antiForgery, ...(epoch ? {'X-CL-Guidance-Epoch':epoch} : {})});

        async function openGuidance() {
          const response = await fetch('/guidance/auth/bootstrap');
          if (response.ok) {
            const data = await response.json();
            antiForgery = data.csrfToken;
            epoch = data.session && data.session.epoch;
            if (data.shell === '/guidance/student/' && data.user.kind === 'student' ||
                data.shell === '/guidance/erp/' && data.user.kind === 'employee') {
              invalidateOtherTabs();
              location.replace(data.shell);
              return;
            }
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
          fetch('/guidance/auth/activity', {method:'POST', headers:headers()}).catch(() => {});
        });
        logout.addEventListener('click', async () => {
          let confirmed = false;
          try { confirmed = (await fetch('/guidance/auth/logout', {method:'POST', headers:headers()})).ok; } catch (_) {}
          antiForgery = undefined;
          epoch = undefined;
          invalidateOtherTabs();
          logout.hidden = true;
          if (confirmed) location.replace('/guidance/');
          else status.textContent = 'Signed out locally. Revocation is awaiting confirmation.';
        });
        openGuidance().catch(() => {status.textContent = 'Guidance is unavailable.';});
        ""","application/javascript; charset=utf-8");
}
