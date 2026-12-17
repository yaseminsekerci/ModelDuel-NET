(function () {
    const KEYS_STORAGE = "modelduel.keys";

    const PRESETS = {
        general: "ASP.NET Core'da N-Layer mimari neden kullanılır? Yeni başlayan birine 3 kısa maddeyle anlat.",
        translate: "Translate into natural Turkish: 'Compare AI models side by side using your own prompts and keep your API keys private.'",
        code: "C# SignalR Hub kullanarak bir odadaki kullanıcılara canlı mesaj gönderen sade bir örnek yaz.",
        summary: "Düzenli Git commit atmanın bir yazılımcıya sağladığı 3 faydayı tek paragrafta özetle."
    };

    const el = {
        historySidebar: document.getElementById("historySidebar"),
        sidebarToggle: document.getElementById("sidebarToggle"),
        closeSidebarBtn: document.getElementById("closeSidebarBtn"),
        historyCount: document.getElementById("historyCount"),
        historyList: document.getElementById("historyList"),
        connStatus: document.getElementById("connStatus"),
        promptInput: document.getElementById("promptInput"),
        modelASelect: document.getElementById("modelASelect"),
        modelBSelect: document.getElementById("modelBSelect"),
        runBtn: document.getElementById("runBtn"),
        stopBtn: document.getElementById("stopBtn"),
        blindToggle: document.getElementById("blindToggle"),
        boardBtn: document.getElementById("boardBtn"),
        boardModal: document.getElementById("boardModal"),
        closeBoardBtn: document.getElementById("closeBoardBtn"),
        resetBoardBtn: document.getElementById("resetBoardBtn"),
        boardList: document.getElementById("boardList"),
        keysBtn: document.getElementById("keysBtn"),
        keysModal: document.getElementById("keysModal"),
        closeModalBtn: document.getElementById("closeModalBtn"),
        saveKeysBtn: document.getElementById("saveKeysBtn"),
        clearKeysBtn: document.getElementById("clearKeysBtn"),
        verifyGeminiBtn: document.getElementById("verifyGeminiBtn"),
        geminiVerifyMsg: document.getElementById("geminiVerifyMsg"),
        openaiKey: document.getElementById("openaiKey"),
        geminiKey: document.getElementById("geminiKey"),
        toast: document.getElementById("toast")
    };

    let models = [];
    let keys = loadKeys();
    let texts = ["", ""];
    let running = false;
    let blindMode = false;
    let revealed = true;
    let currentRunModels = [];
    let lastOutcomes = [];
    let hasVotedThisRound = false;

    const connection = new signalR.HubConnectionBuilder()
        .withUrl("/hubs/duel")
        .withAutomaticReconnect()
        .build();

    connection.onreconnecting(() => setStatus(false, "Yeniden bağlanıyor..."));
    connection.onreconnected(() => setStatus(true, "Canlı Bağlı"));
    connection.onclose(() => setStatus(false, "Çevrimdışı"));

    connection.on("ReceiveStreamUpdate", update => {
        const i = update.targetIndex;
        if (i !== 0 && i !== 1) return;

        if (update.contentDelta) {
            texts[i] += update.contentDelta;
            const body = document.getElementById(`cardBody${i}`);
            body.classList.remove("is-empty");
            body.textContent = texts[i];
        }

        if (update.elapsedMilliseconds > 0) {
            document.getElementById(`cardStat${i}`).textContent =
                `${(update.elapsedMilliseconds / 1000).toFixed(1)} sn`;
        }

        if (update.isComplete && update.errorMessage) {
            const body = document.getElementById(`cardBody${i}`);
            body.classList.remove("is-empty");
            body.textContent = update.errorMessage;
            document.getElementById(`cardStat${i}`).textContent = "Hata";
        }
    });

    connection.on("DuelCompleted", payload => {
        finishRun();
        lastOutcomes = payload?.entry?.result?.outcomes || [];
        lastOutcomes.forEach(o => renderCardStat(o));
        loadHistory();
    });

    function renderCardStat(outcome) {
        const i = outcome.targetIndex;
        if (i !== 0 && i !== 1) return;
        const sec = (outcome.elapsedMilliseconds / 1000).toFixed(2);
        const cost = Number(outcome.estimatedCostUsd || 0).toFixed(4);
        document.getElementById(`cardStat${i}`).textContent = outcome.errorMessage
            ? "Hata"
            : (revealed ? `${sec} sn · $${cost}` : `${sec} sn · Gizli`);
        document.querySelector(`[data-vote="${i}"]`).disabled = Boolean(outcome.errorMessage);
    }

    connection.on("DuelError", msg => {
        finishRun();
        showToast(msg || "Bir hata oluştu.");
    });

    function setStatus(online, text) {
        el.connStatus.textContent = text;
        el.connStatus.classList.toggle("is-online", online);
    }

    function loadKeys() {
        try { return JSON.parse(localStorage.getItem(KEYS_STORAGE) || "{}") || {}; }
        catch { return {}; }
    }

    function showToast(msg) {
        el.toast.textContent = msg;
        el.toast.classList.add("is-visible");
        clearTimeout(showToast._t);
        showToast._t = setTimeout(() => el.toast.classList.remove("is-visible"), 2000);
    }

    async function loadModels() {
        const res = await fetch("/api/models");
        if (!res.ok) return;
        models = await res.json();

        [el.modelASelect, el.modelBSelect].forEach((sel, defaultIdx) => {
            sel.innerHTML = "";
            models.forEach((m, idx) => {
                const opt = document.createElement("option");
                opt.value = `${m.providerId}::${m.model.id}`;
                opt.textContent = m.model.displayName;
                if (idx === defaultIdx) opt.selected = true;
                sel.appendChild(opt);
            });
        });
        syncTitles();
    }

    function findModel(val) {
        const [providerId, modelId] = (val || "").split("::");
        return models.find(m => m.providerId === providerId && m.model.id === modelId);
    }

    function syncTitles() {
        if (blindMode && !revealed) {
            document.getElementById("cardName0").textContent = "Aday A (Gizli)";
            document.getElementById("cardName1").textContent = "Aday B (Gizli)";
            return;
        }

        const source = currentRunModels.length === 2 && revealed
            ? currentRunModels
            : [findModel(el.modelASelect.value), findModel(el.modelBSelect.value)];

        source.forEach((found, i) => {
            if (found) document.getElementById(`cardName${i}`).textContent = found.model.displayName;
        });
    }

    async function startDuel() {
        if (running) return;
        const prompt = el.promptInput.value.trim();
        if (!prompt) {
            showToast("Önce bir soru yaz.");
            el.promptInput.focus();
            return;
        }

        const mA = findModel(el.modelASelect.value);
        const mB = findModel(el.modelBSelect.value);
        if (!mA || !mB) return;

        // Kör mod açıkken iki modeli rastgele sağ/sol kartlara dağıtırız.
        const pair = [mA, mB];
        if (blindMode && Math.random() < 0.5) {
            [pair[0], pair[1]] = [pair[1], pair[0]];
        }

        running = true;
        texts = ["", ""];
        lastOutcomes = [];
        hasVotedThisRound = false;
        currentRunModels = pair;
        revealed = !blindMode;
        el.runBtn.disabled = true;
        el.stopBtn.classList.remove("hidden");
        syncTitles();

        [0, 1].forEach(i => {
            document.getElementById(`card${i}`).classList.remove("is-winner");
            const body = document.getElementById(`cardBody${i}`);
            body.textContent = "Yanıt bekleniyor...";
            body.classList.add("is-empty");
            document.getElementById(`cardStat${i}`).textContent = "Yazıyor...";
            document.querySelector(`[data-vote="${i}"]`).disabled = true;
        });

        const req = {
            prompt,
            targets: pair.map(m => ({
                providerId: m.providerId,
                modelId: m.model.id,
                apiKey: keys[m.providerId] || null
            }))
        };

        try {
            await connection.invoke("StartDuel", req);
        } catch {
            finishRun();
            showToast("Sunucuya bağlanılamadı.");
        }
    }

    function finishRun() {
        running = false;
        el.runBtn.disabled = false;
        el.stopBtn.classList.add("hidden");
    }

    function updateKeysButtonLabel() {
        const hasAny = Boolean((keys.gemini || "").trim() || (keys.openai || "").trim());
        el.keysBtn.textContent = hasAny ? "API Anahtarları ✓" : "API Anahtarları";
    }

    async function verifyGeminiKey() {
        const apiKey = el.geminiKey.value.trim();
        el.verifyGeminiBtn.disabled = true;
        el.verifyGeminiBtn.textContent = "Test ediliyor...";
        el.geminiVerifyMsg.classList.remove("hidden", "is-ok", "is-err");

        try {
            const res = await fetch("/api/providers/gemini/verify", {
                method: "POST",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify({ apiKey })
            });
            const data = await res.json();
            el.geminiVerifyMsg.textContent = data.message || "";
            el.geminiVerifyMsg.classList.add(data.isValid ? "is-ok" : "is-err");
        } catch {
            el.geminiVerifyMsg.textContent = "Sunucuya ulaşılamadı.";
            el.geminiVerifyMsg.classList.add("is-err");
        } finally {
            el.verifyGeminiBtn.disabled = false;
            el.verifyGeminiBtn.textContent = "Test Et";
        }
    }

    async function recordVote(winnerModel, loserModel) {
        try {
            await fetch("/api/leaderboard/vote", {
                method: "POST",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify({
                    winnerModelId: winnerModel.model.id,
                    winnerDisplayName: winnerModel.model.displayName,
                    loserModelId: loserModel.model.id,
                    loserDisplayName: loserModel.model.displayName
                })
            });
        } catch {
            // Silent fallback if offline.
        }
    }

    async function openLeaderboard() {
        el.boardModal.classList.remove("hidden");
        const res = await fetch("/api/leaderboard");
        if (res.ok) {
            renderLeaderboard(await res.json());
        }
    }

    function renderLeaderboard(entries) {
        if (!entries || entries.length === 0) {
            el.boardList.innerHTML = `<p class="modal-note">Henüz oy verilmedi. İki modeli yarıştırıp beğendiğin cevabı seç!</p>`;
            return;
        }

        el.boardList.innerHTML = "";
        entries.forEach((item, idx) => {
            const row = document.createElement("div");
            row.className = "board-row";

            const title = document.createElement("strong");
            title.textContent = `#${idx + 1} ${item.displayName}`;

            const stats = document.createElement("span");
            stats.textContent = `${item.wins}/${item.matches} galibiyet (%${item.winRatePercent})`;

            row.appendChild(title);
            row.appendChild(stats);
            el.boardList.appendChild(row);
        });
    }

    async function loadHistory() {
        try {
            const res = await fetch("/api/history");
            if (!res.ok) return;
            const data = await res.json();
            renderHistory(data.entries || []);
        } catch {
            // Keep existing list if offline.
        }
    }

    function renderHistory(entries) {
        el.historyCount.textContent = String(entries.length);
        el.historyList.innerHTML = "";

        if (!entries.length) {
            const empty = document.createElement("p");
            empty.className = "history-empty";
            empty.textContent = "Henüz düello yapılmadı. İlk sorunu yarıştır!";
            el.historyList.appendChild(empty);
            return;
        }

        entries.forEach(entry => {
            const item = document.createElement("div");
            item.className = "history-item";

            const promptEl = document.createElement("div");
            promptEl.className = "history-prompt";
            promptEl.textContent = entry.result.prompt;

            const metaEl = document.createElement("div");
            metaEl.className = "history-meta";

            const names = document.createElement("span");
            names.textContent = (entry.result.outcomes || []).map(o => o.displayName).join(" vs ");

            const replayBtn = document.createElement("button");
            replayBtn.type = "button";
            replayBtn.className = "replay-btn";
            replayBtn.textContent = "↻ Tekrar";
            replayBtn.addEventListener("click", e => {
                e.stopPropagation();
                applyHistoryModels(entry);
                el.promptInput.value = entry.result.prompt;
                startDuel();
            });

            metaEl.appendChild(names);
            metaEl.appendChild(replayBtn);
            item.appendChild(promptEl);
            item.appendChild(metaEl);

            item.addEventListener("click", () => showHistoryEntry(entry));
            el.historyList.appendChild(item);
        });
    }

    function applyHistoryModels(entry) {
        const outcomes = entry?.result?.outcomes || [];
        if (outcomes[0]) el.modelASelect.value = `${outcomes[0].providerId}::${outcomes[0].modelId}`;
        if (outcomes[1]) el.modelBSelect.value = `${outcomes[1].providerId}::${outcomes[1].modelId}`;
    }

    function showHistoryEntry(entry) {
        if (running) return;
        const outcomes = entry?.result?.outcomes || [];
        el.promptInput.value = entry.result.prompt;
        applyHistoryModels(entry);
        revealed = true;
        currentRunModels = outcomes.map(o => ({
            providerId: o.providerId,
            model: { id: o.modelId, displayName: o.displayName }
        }));
        lastOutcomes = outcomes;
        hasVotedThisRound = true;
        texts = ["", ""];
        syncTitles();

        outcomes.forEach(o => {
            const i = o.targetIndex;
            if (i !== 0 && i !== 1) return;
            texts[i] = o.responseText || o.errorMessage || "";
            const body = document.getElementById(`cardBody${i}`);
            body.classList.remove("is-empty");
            body.textContent = texts[i] || "(Boş yanıt)";
            document.getElementById(`card${i}`).classList.remove("is-winner");
            renderCardStat(o);
        });

        if (window.innerWidth <= 960) {
            el.historySidebar.classList.add("is-collapsed");
        }
    }

    function init3DTilt() {
        if (window.matchMedia("(prefers-reduced-motion: reduce)").matches) return;

        document.querySelectorAll("[data-tilt]").forEach(surface => {
            surface.addEventListener("pointermove", e => {
                if (e.pointerType !== "mouse") return;
                const tag = e.target.tagName;
                if (tag === "TEXTAREA" || tag === "SELECT" || tag === "INPUT") {
                    surface.style.setProperty("--rx", "0deg");
                    surface.style.setProperty("--ry", "0deg");
                    return;
                }

                const rect = surface.getBoundingClientRect();
                const px = (e.clientX - rect.left) / rect.width;
                const py = (e.clientY - rect.top) / rect.height;
                const rx = (0.5 - py) * 3.4;
                const ry = (px - 0.5) * 3.4;

                surface.style.setProperty("--mx", `${(px * 100).toFixed(1)}%`);
                surface.style.setProperty("--my", `${(py * 100).toFixed(1)}%`);
                surface.style.setProperty("--rx", `${rx.toFixed(2)}deg`);
                surface.style.setProperty("--ry", `${ry.toFixed(2)}deg`);
            });

            surface.addEventListener("pointerleave", () => {
                surface.style.setProperty("--rx", "0deg");
                surface.style.setProperty("--ry", "0deg");
            });
        });
    }

    function bindEvents() {
        el.sidebarToggle.addEventListener("click", () => {
            el.historySidebar.classList.toggle("is-collapsed");
        });

        el.closeSidebarBtn.addEventListener("click", () => {
            el.historySidebar.classList.add("is-collapsed");
        });
        document.querySelectorAll(".q-pill").forEach(btn => {
            btn.addEventListener("click", () => {
                document.querySelectorAll(".q-pill").forEach(b => b.classList.remove("is-active"));
                btn.classList.add("is-active");
                el.promptInput.value = PRESETS[btn.dataset.preset] || "";
            });
        });

        el.blindToggle.addEventListener("click", () => {
            if (running) return;
            blindMode = !blindMode;
            el.blindToggle.classList.toggle("is-active", blindMode);
            el.blindToggle.setAttribute("aria-pressed", String(blindMode));
            el.blindToggle.textContent = blindMode ? "🎭 Kör Mod: Açık" : "🎭 Kör Mod: Kapalı";
            revealed = !blindMode;
            syncTitles();
        });

        el.modelASelect.addEventListener("change", () => { currentRunModels = []; syncTitles(); });
        el.modelBSelect.addEventListener("change", () => { currentRunModels = []; syncTitles(); });
        el.runBtn.addEventListener("click", startDuel);
        el.stopBtn.addEventListener("click", () => connection.invoke("StopDuel"));

        el.promptInput.addEventListener("keydown", e => {
            if ((e.ctrlKey || e.metaKey) && e.key === "Enter") {
                e.preventDefault();
                startDuel();
            }
        });

        document.querySelectorAll("[data-copy]").forEach(btn => {
            btn.addEventListener("click", () => {
                const i = Number(btn.dataset.copy);
                if (!texts[i]) return;
                navigator.clipboard.writeText(texts[i]);
                showToast("Kopyalandı");
            });
        });

        document.querySelectorAll("[data-vote]").forEach(btn => {
            btn.addEventListener("click", async () => {
                const winner = Number(btn.dataset.vote);
                const loser = winner === 0 ? 1 : 0;

                if (!revealed) {
                    revealed = true;
                    syncTitles();
                    lastOutcomes.forEach(o => renderCardStat(o));
                    [0, 1].forEach(i => {
                        const card = document.getElementById(`card${i}`);
                        card.classList.remove("is-revealing");
                        void card.offsetWidth;
                        card.classList.add("is-revealing");
                    });
                }

                [0, 1].forEach(i => document.getElementById(`card${i}`).classList.toggle("is-winner", i === winner));
                const winnerName = document.getElementById(`cardName${winner}`).textContent;

                if (!hasVotedThisRound && currentRunModels.length === 2) {
                    hasVotedThisRound = true;
                    await recordVote(currentRunModels[winner], currentRunModels[loser]);
                }

                showToast(`🏆 Kazanan: ${winnerName}`);
            });
        });

        el.boardBtn.addEventListener("click", openLeaderboard);
        el.closeBoardBtn.addEventListener("click", () => el.boardModal.classList.add("hidden"));
        el.boardModal.addEventListener("click", e => {
            if (e.target === el.boardModal) el.boardModal.classList.add("hidden");
        });
        el.resetBoardBtn.addEventListener("click", async () => {
            const res = await fetch("/api/leaderboard", { method: "DELETE" });
            if (res.ok) renderLeaderboard(await res.json());
            showToast("Skorlar sıfırlandı");
        });

        el.keysBtn.addEventListener("click", () => {
            el.openaiKey.value = keys.openai || "";
            el.geminiKey.value = keys.gemini || "";
            el.geminiVerifyMsg.classList.add("hidden");
            el.keysModal.classList.remove("hidden");
        });

        el.verifyGeminiBtn.addEventListener("click", verifyGeminiKey);

        el.closeModalBtn.addEventListener("click", () => el.keysModal.classList.add("hidden"));
        el.keysModal.addEventListener("click", e => {
            if (e.target === el.keysModal) el.keysModal.classList.add("hidden");
        });

        el.saveKeysBtn.addEventListener("click", () => {
            keys = { openai: el.openaiKey.value.trim(), gemini: el.geminiKey.value.trim() };
            localStorage.setItem(KEYS_STORAGE, JSON.stringify(keys));
            updateKeysButtonLabel();
            el.keysModal.classList.add("hidden");
            showToast("Anahtarlar kaydedildi");
        });

        el.clearKeysBtn.addEventListener("click", () => {
            keys = {};
            localStorage.removeItem(KEYS_STORAGE);
            el.openaiKey.value = "";
            el.geminiKey.value = "";
            el.geminiVerifyMsg.classList.add("hidden");
            updateKeysButtonLabel();
            showToast("Anahtarlar temizlendi");
        });
    }

    async function init() {
        if (window.innerWidth <= 960) {
            el.historySidebar.classList.add("is-collapsed");
        }
        bindEvents();
        init3DTilt();
        updateKeysButtonLabel();
        el.promptInput.value = PRESETS.general;
        await Promise.all([loadModels(), loadHistory()]);
        try {
            await connection.start();
            setStatus(true, "Canlı Bağlı");
        } catch {
            setStatus(false, "Bağlantı yok");
        }
    }

    init();
})();
