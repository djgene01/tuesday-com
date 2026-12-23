document.addEventListener("click", event => {
    const button = event.target.closest(".command [data-move]");
    if (!button) return;
    const row = button.closest(".widget");
    if (button.dataset.move === "up" && row.previousElementSibling) row.previousElementSibling.before(row);
    if (button.dataset.move === "down" && row.nextElementSibling) row.nextElementSibling.after(row);
    button.focus();
});
document.addEventListener("submit", event => {
    if (event.target.closest(".command .generate")) {
        const button = event.target.querySelector("button");
        button.disabled = true;
        button.textContent = "Preparing briefing…";
    }
});
