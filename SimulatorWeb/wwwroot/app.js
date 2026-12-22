// 戰情看板全螢幕切換（Blazor 透過 JS interop 呼叫）
window.mockcnc = {
    toggleFullscreen: function (element) {
        if (document.fullscreenElement) {
            document.exitFullscreen();
            return false;
        }
        (element || document.documentElement).requestFullscreen();
        return true;
    },
    isFullscreen: function () {
        return !!document.fullscreenElement;
    },
    // 戰情看板色調偏好，存在瀏覽器
    getTheme: function () {
        try { return localStorage.getItem("mockcnc.dashboardTheme"); } catch { return null; }
    },
    setTheme: function (theme) {
        try { localStorage.setItem("mockcnc.dashboardTheme", theme); } catch { }
    }
};

// 電流曲線的讀值提示：滑鼠移動，或取得焦點後用左右鍵，對齊最近的一筆讀值
(function () {
    const WINDOW_SECONDS = 300; // 與 CurrentLoop.HistoryWindow 相同
    let chart = null; // 目前顯示提示的曲線
    let target = 0;   // 滑鼠：指到幾秒前；鍵盤（pinned）：選到的時間點（毫秒）
    let pinned = false;

    function readPoints(el) {
        return (el.dataset.points || "").split(";").filter(Boolean).map(p => p.split(",").map(Number));
    }

    function hide() {
        if (chart) chart.classList.remove("hover");
        chart = null;
        pinned = false;
    }

    function show() {
        if (!chart) return;
        const points = chart.isConnected ? readPoints(chart) : [];
        if (points.length === 0) { hide(); return; }
        const now = Number(chart.dataset.now);
        const ago = pinned ? (now - target) / 1000 : target;
        const [seconds, amps, watts] = points.reduce((a, b) => Math.abs(b[0] - ago) < Math.abs(a[0] - ago) ? b : a);

        const tip = chart.querySelector(".chart-tip");
        const time = new Date(now - seconds * 1000).toLocaleTimeString("zh-TW", { hour12: false });
        tip.textContent = `${amps.toFixed(2)} A · ${Math.round(watts).toLocaleString()} W · ${time}`;
        chart.classList.add("hover");

        const width = chart.querySelector(".chart-plot").clientWidth;
        const x = width * (1 - seconds / WINDOW_SECONDS);
        chart.querySelector(".chart-cross").style.left = `${x}px`;
        tip.style.left = `${Math.max(0, Math.min(width - tip.offsetWidth, x - tip.offsetWidth / 2))}px`;
        return now - seconds * 1000;
    }

    document.addEventListener("pointermove", e => {
        const el = e.target instanceof Element ? e.target.closest(".current-chart") : null;
        if (el !== chart && !(pinned && !el)) hide();
        if (!el) return;
        const box = el.querySelector(".chart-plot").getBoundingClientRect();
        chart = el;
        pinned = false;
        target = WINDOW_SECONDS * (1 - (e.clientX - box.left) / box.width);
        show();
    });
    document.addEventListener("pointerleave", () => { if (!pinned) hide(); });

    document.addEventListener("keydown", e => {
        const el = document.activeElement;
        if (!el || !el.classList.contains("current-chart")) return;
        if (e.key === "Escape") { hide(); return; }
        if (e.key !== "ArrowLeft" && e.key !== "ArrowRight") return;
        e.preventDefault();
        const times = readPoints(el).map(p => Number(el.dataset.now) - p[0] * 1000);
        if (times.length === 0) return;
        let index = times.length - 1;
        if (pinned && chart === el) {
            index = times.reduce((best, t, i) => Math.abs(t - target) < Math.abs(times[best] - target) ? i : best, 0);
            index = Math.max(0, Math.min(times.length - 1, index + (e.key === "ArrowLeft" ? -1 : 1)));
        }
        if (chart !== el) hide();
        chart = el;
        pinned = true;
        target = times[index];
        show();
    });
    document.addEventListener("focusout", () => { if (pinned) hide(); });

    setInterval(show, 1000); // 曲線每秒往左移，提示跟著更新
})();
