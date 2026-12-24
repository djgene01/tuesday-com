(() => {
    document.addEventListener("change", e => {
        if (!e.target.matches("[data-image-picker]")) return;
        const preview = e.target.closest(".image-picker").querySelector(".chosen-image");
        preview.hidden = !e.target.value;
        if (e.target.value) preview.src = "/marketing/images/" + encodeURIComponent(e.target.value);
    });
    document.addEventListener("click", async e => {
        const button = e.target.closest("[data-refresh-images]");
        if (!button) return;
        const picker = button.closest(".image-picker");
        const menu = picker.querySelector("select");
        const status = picker.querySelector("[data-refresh-result]");
        button.disabled = true;
        try {
            const res = await fetch("/marketing/images/recent", {redirect:"error", cache:"no-store"});
            if (!res.ok) throw new Error();
            const images = await res.json();
            const current = menu.selectedOptions[0];
            const options = images.map(item => new Option(item.shape + " · " + item.prompt.slice(0,70), item.id));
            if (current?.value && !options.some(o => o.value === current.value)) options.push(current);
            menu.replaceChildren(menu.options[0], ...options);
            menu.value = current?.value || "";
            status.textContent = images.length ? "Updated. Newest images appear first." : "No images ready yet.";
        } catch { status.textContent = "Could not refresh. Try again."; }
        finally { button.disabled = false; }
    });
    document.addEventListener("submit", e => {
        const button = e.target.querySelector(".images form button.primary");
        if (button) {
            button.disabled = true;
            button.textContent = "Sending brief…";
        }
    });
    function watch() {
        const box = document.querySelector("[data-visual-job]");
        if (!box || box.dataset.watching) return;
        box.dataset.watching = "true";
        const form = document.querySelector(".image-workspace form");
        let changed = false;
        form?.addEventListener("input", () => { changed = true; }, { once: true });
        async function poll() {
            if (!box.isConnected) return;
            try {
                const res = await fetch("/marketing/images/" + box.dataset.visualJob + "/status", {redirect:"error", cache:"no-store"});
                if (!res.ok) return;
                const {state} = await res.json();
                if (state === "Ready" || state === "Failed") {
                    if (!box.isConnected) return;
                    if (!changed) location.reload();
                    else box.querySelector("h2").textContent = "Generation finished. Open it in your library to review.";
                    return;
                }
                if (state === "Generating") box.querySelector("h2").textContent = "Creating your image…";
            } catch { return; }
            setTimeout(poll, 6000);
        }
        setTimeout(poll, 6000);
    }
    watch();
    window.addEventListener("load", () => window.Blazor?.addEventListener("enhancedload", watch));
})();
