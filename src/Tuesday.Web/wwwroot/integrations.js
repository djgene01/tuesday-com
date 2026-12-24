// Only validate on request. Keep unsaved values in their original inputs, never in storage.
(() => {
    // A normal link navigation keeps the portal's form-action policy same-origin.
    const signIn = document.querySelector(".oauth-box a[data-provider-signin]");
    if (signIn && signIn.protocol === "https:" && ["accounts.google.com", "login.microsoftonline.com",
        "www.linkedin.com", "www.facebook.com"].includes(signIn.hostname)) location.replace(signIn.href);

    function legacyLink() {
        if (location.pathname === "/account/tokens" && !location.search && location.hash === "#mcp")
            location.replace("/account/tokens?setup=mcp#mcp");
    }
    legacyLink();
    window.addEventListener("hashchange", legacyLink);

    document.addEventListener("submit", async event => {
        const form = event.target;
        if (!form.matches("[data-connection-form]") || event.submitter?.value !== "check") return;
        const result = form.querySelector(".field-result");
        if (!result) return;
        event.preventDefault();
        const body = new FormData(form);
        body.set("action", "check");
        const button = event.submitter;
        button.disabled = true;
        result.textContent = "Checking fields…";
        delete result.dataset.checkResult;
        try {
            const response = await fetch(form.getAttribute("action") || location.href, {
                method: "POST", body, mode: "same-origin", redirect: "error", cache: "no-store"
            });
            if (!response.ok) throw new Error();
            const doc = new DOMParser().parseFromString(await response.text(), "text/html");
            const message = doc.querySelector(".field-result[data-check-result]");
            if (!message) throw new Error();
            if (!result.textContent) return; // An input changed while waiting.
            result.dataset.checkResult = message.dataset.checkResult;
            result.textContent = message.textContent;
        } catch {
            result.dataset.checkResult = "error";
            result.textContent = "Couldn’t check these fields. Reload and confirm you’re signed in as an administrator.";
        } finally {
            button.disabled = false;
        }
    });
    document.addEventListener("input", event => {
        const result = event.target.closest("[data-connection-form]")?.querySelector(".field-result");
        if (result) result.textContent = "";
    });

    function enableCopy() {
        const button = document.querySelector("[data-copy-request]");
        if (!button || !navigator.clipboard) return;
        const label = button.textContent;
        button.hidden = false;
        button.onclick = async () => {
            try {
                await navigator.clipboard.writeText(button.previousElementSibling.textContent);
                button.textContent = label.includes("URL") ? "Redirect URL copied" : "Request copied";
            } catch {
                button.textContent = "Select the example above to copy it";
            }
        };
    }
    enableCopy();
    window.addEventListener("load", () => window.Blazor?.addEventListener("enhancedload", enableCopy));
})();
