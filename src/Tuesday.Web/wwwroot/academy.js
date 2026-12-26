(() => {
    function init() {
        const print = document.querySelector("[data-print-academy]");
        if (print) print.onclick = () => window.print();
        const root = document.querySelector("[data-academy]");
        if (!root || root._academyReady) return;
        root._academyReady = true;
        const find = s => root.querySelector(s);
        const all = s => [...root.querySelectorAll(s)];
        const lesson = root.dataset.lesson || "";
        async function send(action, fields = {}) {
            const token = find('[name="__RequestVerificationToken"]').value;
            const result = await fetch("/academy/learn/" + action, {
                method: "POST", redirect: "error", keepalive: action === "resume" || action === "dismiss",
                body: new URLSearchParams({ __RequestVerificationToken: token, lesson, ...fields })
            });
            if (!result.ok) throw new Error(result.status === 429
                ? "Please wait a minute before trying again."
                : result.status === 503 ? "Hermes is unavailable. Try again later."
                : "Unable to save. Refresh the page and try again.");
            return result;
        }
        find(".academy-intro a")?.addEventListener("click", () => send("dismiss").catch(() => {}));
        find("[data-dismiss]")?.addEventListener("click", async () => {
            try { await send("dismiss"); root.remove(); }
            catch (error) { find("[role=status]").textContent = error.message; }
        });
        let path = "All";
        function filter() {
            const term = find("[data-search]").value.trim().toLowerCase();
            const cards = all("[data-category]");
            for (const card of cards) {
                card.hidden = (path !== "All" && card.dataset.category !== path)
                    || !card.textContent.toLowerCase().includes(term);
            }
            find("[data-empty]").hidden = cards.some(c => !c.hidden);
        }
        find("[data-search]")?.addEventListener("input", filter);
        all("[data-path]").forEach(tab => tab.onclick = () => {
            path = tab.dataset.path;
            all("[data-path]").forEach(b => b.setAttribute("aria-pressed", b === tab));
            filter();
        });
        all("[data-answer]").forEach(b => b.onclick = async () => {
            const feedback = find("[data-feedback]");
            const practice = find("[data-practice]");
            if (practice && !practice.checked) {
                feedback.textContent = "Complete the practice steps, then check the box before answering.";
                practice.focus();
                return;
            }
            all("[data-answer]").forEach(x => x.disabled = true);
            try {
                const result = await (await send("answer", {answer: b.dataset.answer, practice: practice?.checked ? "yes" : "no"})).json();
                feedback.textContent = (result.correct ? "✓ Complete. " : "Try again. ") + result.explanation;
                if (result.correct) {
                    find("[data-answers]").hidden = true;
                    find("[data-next]").hidden = false;
                    const meter = find("progress");
                    meter.value = result.count ?? meter.value + 1;
                    find("#ac-count").textContent = meter.value + " of " + meter.max + " complete";
                    find('[aria-current="page"] b').textContent = "✓";
                    const certificate = result.earned ? find("[data-certificate]") : null;
                    if (certificate) certificate.hidden = false;
                    (certificate || find("[data-next]")).focus();
                }
            } catch (error) { feedback.textContent = error.message; }
            finally { all("[data-answer]").forEach(x => x.disabled = false); }
        });
        find("[data-coach]")?.addEventListener("submit", async e => {
            e.preventDefault();
            const button = e.target.querySelector("button"), reply = find("[data-reply]");
            const question = e.target.querySelector("textarea").value.trim();
            if (question.length < 3) { reply.textContent = "Enter a question first."; return; }
            button.disabled = true;
            reply.textContent = "Asking Hermes…";
            try { reply.textContent = (await (await send("coach", {question})).json()).reply; }
            catch (error) { reply.textContent = error.message; }
            finally { button.disabled = false; }
        });
        const video = find("video");
        if (!video) return;
        const captions = find("track");
        const transcript = find("[data-transcript]"), chapters = find("[data-chapters]");
        const search = find("[data-find]"), track = video.textTracks[0];
        function highlight() {
            const buttons = all("[data-time]");
            const active = buttons.filter(b => Number(b.dataset.time) <= video.currentTime).pop();
            for (const b of buttons) b.setAttribute("aria-current", b === active);
            if (track) for (const row of transcript.children)
                row.setAttribute("aria-current", +row.dataset.cue <= video.currentTime && video.currentTime < +row.dataset.end);
        }
        function fill() {
            transcript.replaceChildren();
            for (const cue of Array.from(track?.cues || [])) {
                const line = cue.text.replace(/\s+/g," ");
                if (!line.toLowerCase().includes(search.value.trim().toLowerCase())) continue;
                const b = document.createElement("button"), t = Math.floor(cue.startTime);
                const time = document.createElement("time");
                time.textContent = Math.floor(t/60) + ":" + String(t%60).padStart(2,"0");
                b.append(time, line);
                b.dataset.cue = cue.startTime;
                b.dataset.end = cue.endTime;
                transcript.append(b);
            }
            if (!transcript.children.length) transcript.textContent = captions.readyState === 3
                ? "Captions unavailable. Refresh to retry."
                : track?.cues?.length ? "No matches." : "Loading captions…";
            highlight();
        }
        captions.addEventListener("load", fill);
        captions.addEventListener("error", fill);
        if (track?.mode === "disabled") track.mode = "hidden";
        search.oninput = fill;
        all("[data-mode]").forEach(btn => btn.onclick = () => {
            chapters.hidden = btn.dataset.mode !== "chapters";
            transcript.hidden = search.hidden = !chapters.hidden;
            all("[data-mode]").forEach(b => b.setAttribute("aria-pressed", b === btn));
            if (chapters.hidden) { fill(); search.focus(); }
        });
        find(".ac-scroll").onclick = e => {
            const b = e.target.closest("button");
            if (!b) return;
            video.currentTime = Number(b.dataset.time ?? b.dataset.cue) + .03;
            video.play().catch(() => {});
        };
        function resume() {
            if (+video.dataset.resume > 0) video.currentTime = +video.dataset.resume;
            highlight();
        }
        if (video.readyState) resume();
        else video.addEventListener("loadedmetadata", resume, {once:true});
        if (track?.cues?.length) fill();
        let last = -1, played = false, savedAt = 0;
        async function save() {
            const seconds = Math.floor(video.currentTime);
            if (!played || last === seconds || !Number.isFinite(seconds)) return;
            last = seconds;
            savedAt = Date.now();
            try {
                await send("resume", {seconds});
                find("[data-sync]").textContent = "";
            } catch {
                last = -1;
                find("[data-sync]").textContent = "Playback position could not be saved.";
            }
        }
        video.onplay = () => { played = true; save(); };
        video.onpause = save;
        video.ontimeupdate = () => {
            highlight();
            if (Date.now() - savedAt > 15000) save();
        };
        // A page restored from the browser cache can be hidden more than once.
        window.addEventListener("pagehide", save);
    }
    init();
    window.Blazor?.addEventListener("enhancedload", init);
})();
