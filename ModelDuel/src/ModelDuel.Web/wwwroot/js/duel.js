(function () {
    const STORAGE_KEYS = "modelduel.apiKeys.v1";

    const PRESETS = {
        code: {
            prompt: "Write an optimized C# SignalR Hub for real-time multiplayer game lobby synchronization, including group management and disconnect handling.",
            tags: ["#SignalR", "#DotNet9", "#Multiplayer", "#CodeGeneration"]
        },
        creative: {
            prompt: "Write a crisp 4-sentence product launch pitch in Turkish and English for a self-hosted .NET AI evaluation studio called ModelDuel.",
            tags: ["#Copywriting", "#Bilingual", "#LaunchPitch"]
        },
        debugging: {
            prompt: "Debug this C# snippet: why does calling .Result inside an ASP.NET Core controller risk deadlocks or thread-pool starvation, and how do we fix it with async/await?",
            tags: ["#Debugging", "#AsyncAwait", "#AspNetCore"]
        },
        json: {
            prompt: "Return a clean JSON object evaluating two LLM responses across accuracy, latency, and cost efficiency with recommended winner.",
            tags: ["#JSON", "#StructuredOutput", "#Judge"]
        },
        translation: {
            prompt: "Translate into natural technical Turkish: 'Run side-by-side streaming LLM benchmarks on your own prompts while keeping every API key local.'",
            tags: ["#Translation", "#Turkish", "#Localization"]
        },
        custom: {
            prompt: "",
            tags: ["#CustomPrompt", "#ModelDuel"]
        }
    };

    const state = {
        models: [],
        apiKeys: loadApiKeys(),
        running: false,
        roundCount: 0,
        lastResult: null,
        diffMode: false,
        cards: [createEmptyCardState(), createEmptyCardState()],
        timers: [null, null],
        startedAt: [0, 0]
    };

    const el = {
        signalrPill: document.getElementById("signalrPill"),
        signalrText: document.getElementById("signalrText"),
        apiKeysBtn: document.getElementById("apiKeysBtn"),
        historyBtn: document.getElementById("historyBtn"),
        statsRuns: document.getElementById("statsRuns"),
        statsLatency: document.getElementById("statsLatency"),
        statsCost: document.getElementById("statsCost"),
        statsHistory: document.getElementById("statsHistory"),
        promptInput: document.getElementById("promptInput"),
        promptCounters: document.getElementById("promptCounters"),
        tagList: document.getElementById("tagList"),
        tempSelect: document.getElementById("tempSelect"),
        modelASelect: document.getElementById("modelASelect"),
        modelBSelect: document.getElementById("modelBSelect"),
        modelAMeta: document.getElementById("modelAMeta"),
        modelBMeta: document.getElementById("modelBMeta"),
        runBtn: document.getElementById("runBtn"),
        stopBtn: document.getElementById("stopBtn"),
        resetBtn: document.getElementById("resetBtn"),
        roundCounter: document.getElementById("roundCounter"),
        summaryText: document.getElementById("summaryText"),
        shareReportBtn: document.getElementById("shareReportBtn"),
        toggleGlobalDiffBtn: document.getElementById("toggleGlobalDiffBtn"),
        apiKeysModal: document.getElementById("apiKeysModal"),
        openaiKeyInput: document.getElementById("openaiKeyInput"),
        geminiKeyInput: document.getElementById("geminiKeyInput"),
        historyModal: document.getElementById("historyModal"),
        historyList: document.getElementById("historyList"),
        inspectModal: document.getElementById("inspectModal"),
        inspectModalTitle: document.getElementById("inspectModalTitle"),
        inspectModalContent: document.getElementById("inspectModalContent"),
        toast: document.getElementById("toast")
    };

    function createEmptyCardState() {
        return { text: "", outcome: null, error: null, tokens: 0 };
    }

    function loadApiKeys() {
        try {
            return JSON.parse(localStorage.getItem(STORAGE_KEYS) || "{}") || {};
        } catch {
            return {};
        }
    }

    function saveApiKeys(keys) {
        state.apiKeys = keys;
        localStorage.setItem(STORAGE_KEYS, JSON.stringify(keys));
        updateApiKeyBadge();
    }

    function updateApiKeyBadge() {
        const count = ["openai", "gemini"].filter(k => (state.apiKeys[k] || "").trim().length > 0).length;
        el.apiKeysBtn.textContent = `🔑 API Keys (${count} Active)`;
    }

    function showToast(message) {
        el.toast.textContent = message;
        el.toast.classList.add("is-visible");
        clearTimeout(showToast._timer);
        showToast._timer = setTimeout(() => el.toast.classList.remove("is-visible"), 2200);
    }

    // SignalR setup
    const connection = new signalR.HubConnectionBuilder()
        .withUrl("/hubs/duel")
        .withAutomaticReconnect()
        .build();

    function setConnectionStatus(connected, label) {
        el.signalrPill.classList.toggle("is-offline", !connected);
        el.signalrText.textContent = label;
    }

    connection.onreconnecting(() => setConnectionStatus(false, "SignalR Reconnecting..."));
    connection.onreconnected(() => setConnectionStatus(true, "SignalR Connected"));
    connection.onclose(() => setConnectionStatus(false, "SignalR Offline"));

    connection.on("ReceiveStreamUpdate", update => {
        const idx = update.targetIndex;
        if (idx !== 0 && idx !== 1) return;

        const card = state.cards[idx];
        if (update.contentDelta) {
            card.text += update.contentDelta;
            renderCardOutput(idx);
        }

        if (typeof update.estimatedOutputTokens === "number" && update.estimatedOutputTokens > 0) {
            card.tokens = update.estimatedOutputTokens;
        }

        if (update.elapsedMilliseconds > 0) {
            updateLiveMetrics(idx, update.elapsedMilliseconds, card.tokens);
        }

        if (update.isComplete) {
            stopCardTimer(idx);
            if (update.errorMessage) {
                card.error = update.errorMessage;
                setCardState(idx, "error", "Error", update.errorMessage);
            } else {
                setCardState(idx, "complete", "Complete", `✓ Complete · finish: ${update.finishReason || "stop"}`);
            }
        }
    });

    connection.on("DuelCompleted", payload => {
        state.running = false;
        el.runBtn.disabled = false;
        el.stopBtn.disabled = true;
        stopCardTimer(0);
        stopCardTimer(1);

        if (payload && payload.entry && payload.entry.result) {
            state.lastResult = payload.entry.result;
            applyFinalOutcomes(payload.entry.result);
        }

        if (payload && payload.stats) {
            renderTelemetryStats(payload.stats);
        }
    });

    connection.on("DuelError", message => {
        state.running = false;
        el.runBtn.disabled = false;
        el.stopBtn.disabled = true;
        stopCardTimer(0);
        stopCardTimer(1);
        showToast(message || "Duel failed.");
    });

    async function init() {
        updateApiKeyBadge();
        bindEvents();
        applyPreset("code");

        await Promise.all([loadModels(), loadHistoryStats()]);

        try {
            await connection.start();
            setConnectionStatus(true, "SignalR Connected");
        } catch {
            setConnectionStatus(false, "SignalR Fallback (REST)");
        }
    }

    async function loadModels() {
        const res = await fetch("/api/models");
        if (!res.ok) return;
        state.models = await res.json();

        populateSelect(el.modelASelect, 0);
        populateSelect(el.modelBSelect, 1);
        updateSelectorMeta(0);
        updateSelectorMeta(1);
        syncCardHeaders();
    }

    function populateSelect(selectEl, defaultIndex) {
        selectEl.innerHTML = "";
        state.models.forEach((item, idx) => {
            const opt = document.createElement("option");
            opt.value = `${item.providerId}::${item.model.id}`;
            const keyMark = item.model.requiresApiKey ? " (BYOK)" : " (Free Demo)";
            opt.textContent = `${item.model.displayName} — ${item.providerDisplayName}${keyMark}`;
            if (idx === defaultIndex) opt.selected = true;
            selectEl.appendChild(opt);
        });
    }

    function parseSelection(value) {
        const [providerId, modelId] = (value || "").split("::");
        return state.models.find(m => m.providerId === providerId && m.model.id === modelId) || null;
    }

    function updateSelectorMeta(idx) {
        const select = idx === 0 ? el.modelASelect : el.modelBSelect;
        const metaEl = idx === 0 ? el.modelAMeta : el.modelBMeta;
        const selected = parseSelection(select.value);
        if (!selected) {
            metaEl.textContent = "";
            return;
        }
        const ctxK = Math.round(selected.model.contextWindowTokens / 1000);
        const keyHint = selected.model.requiresApiKey
            ? ((state.apiKeys[selected.providerId] || "").trim() ? "Key configured" : "API key needed")
            : "No key needed";
        metaEl.textContent = `${ctxK}k context · $${selected.model.inputCostPerMillionTokens}/1M in · ${keyHint}`;
    }

    function syncCardHeaders() {
        [0, 1].forEach(idx => {
            const selected = parseSelection((idx === 0 ? el.modelASelect : el.modelBSelect).value);
            if (!selected) return;
            document.getElementById(`cardKicker${idx}`).textContent =
                `MODEL ${idx === 0 ? "A" : "B"}: ${selected.providerDisplayName.toUpperCase()}`;
            document.getElementById(`cardTitle${idx}`).textContent = selected.model.displayName;
            document.getElementById(`cardBadge${idx}`).textContent =
                selected.providerId.slice(0, 2).toUpperCase();
        });
    }

    async function loadHistoryStats() {
        const res = await fetch("/api/history");
        if (!res.ok) return;
        const data = await res.json();
        if (data.stats) {
            renderTelemetryStats(data.stats);
        }
        return data.entries || [];
    }

    function renderTelemetryStats(stats) {
        el.statsRuns.textContent = `${stats.totalRuns} runs`;
        el.statsLatency.textContent = stats.totalRuns > 0 ? `${stats.averageLatencySeconds.toFixed(2)}s` : "—";
        el.statsCost.textContent = `$${Number(stats.totalCostUsd || 0).toFixed(4)}`;
        el.statsHistory.textContent = `${stats.historyCount} saved`;
    }

    function applyPreset(name) {
        const preset = PRESETS[name] || PRESETS.custom;
        document.querySelectorAll(".preset-tab").forEach(btn => {
            btn.classList.toggle("is-active", btn.dataset.preset === name);
        });
        if (name !== "custom") {
            el.promptInput.value = preset.prompt;
        }
        el.tagList.innerHTML = preset.tags.map(t => `<span class="tag-chip">${t}</span>`).join("");
        updatePromptCounters();
    }

    function updatePromptCounters() {
        const text = el.promptInput.value;
        const words = text.trim() ? text.trim().split(/\s+/).length : 0;
        el.promptCounters.textContent = `${text.length} characters · ${words} words · Ctrl+Enter to Run`;
    }

    async function startDuel() {
        if (state.running) return;
        const prompt = el.promptInput.value.trim();
        if (!prompt) {
            showToast("Lütfen bir prompt yazın.");
            el.promptInput.focus();
            return;
        }

        const modelA = parseSelection(el.modelASelect.value);
        const modelB = parseSelection(el.modelBSelect.value);
        if (!modelA || !modelB) {
            showToast("İki model seçin.");
            return;
        }

        state.running = true;
        state.roundCount += 1;
        state.diffMode = false;
        state.lastResult = null;
        el.roundCounter.textContent = `ROUND #${state.roundCount}`;
        el.runBtn.disabled = true;
        el.stopBtn.disabled = false;
        syncCardHeaders();

        [0, 1].forEach(idx => {
            state.cards[idx] = createEmptyCardState();
            renderCardOutput(idx);
            setCardState(idx, "streaming", "Streaming", "Streaming live chunks...");
            resetCardMetrics(idx);
            startCardTimer(idx);
        });

        const request = {
            prompt,
            temperature: parseFloat(el.tempSelect.value || "0.7"),
            targets: [
                { providerId: modelA.providerId, modelId: modelA.model.id, apiKey: state.apiKeys[modelA.providerId] || null },
                { providerId: modelB.providerId, modelId: modelB.model.id, apiKey: state.apiKeys[modelB.providerId] || null }
            ]
        };

        if (connection.state === signalR.HubConnectionState.Connected) {
            try {
                await connection.invoke("StartDuel", request);
                return;
            } catch {
                // Fall back to HTTP POST below if SignalR call fails.
            }
        }

        try {
            const res = await fetch("/api/duels", {
                method: "POST",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify(request)
            });
            const payload = await res.json();
            if (!res.ok) {
                throw new Error(payload.error || "Duel request failed.");
            }
            state.lastResult = payload.result;
            applyFinalOutcomes(payload.result);
            if (payload.stats) renderTelemetryStats(payload.stats);
        } catch (err) {
            showToast(err.message || "Duel error");
        } finally {
            state.running = false;
            el.runBtn.disabled = false;
            el.stopBtn.disabled = true;
            stopCardTimer(0);
            stopCardTimer(1);
        }
    }

    async function stopDuel() {
        if (!state.running) return;
        if (connection.state === signalR.HubConnectionState.Connected) {
            await connection.invoke("StopDuel");
        }
    }

    function resetWorkbench() {
        if (state.running) return;
        state.cards = [createEmptyCardState(), createEmptyCardState()];
        state.lastResult = null;
        state.diffMode = false;
        [0, 1].forEach(idx => {
            renderCardOutput(idx);
            setCardState(idx, "idle", "Ready", "Ready for duel");
            resetCardMetrics(idx);
        });
        el.summaryText.textContent = "Run a duel to compare latency, token cost, and generation speed side by side.";
    }

    function startCardTimer(idx) {
        stopCardTimer(idx);
        state.startedAt[idx] = performance.now();
        state.timers[idx] = setInterval(() => {
            const ms = performance.now() - state.startedAt[idx];
            document.getElementById(`cardTimer${idx}`).textContent = `${(ms / 1000).toFixed(2)}s`;
        }, 70);
    }

    function stopCardTimer(idx) {
        if (state.timers[idx]) {
            clearInterval(state.timers[idx]);
            state.timers[idx] = null;
        }
    }

    function resetCardMetrics(idx) {
        document.getElementById(`cardTimer${idx}`).textContent = "0.00s";
        document.getElementById(`mTime${idx}`).textContent = "—";
        document.getElementById(`mTokens${idx}`).textContent = "—";
        document.getElementById(`mCost${idx}`).textContent = "—";
        document.getElementById(`mSpeed${idx}`).textContent = "—";
        ["bTime", "bTokens", "bCost", "bSpeed"].forEach(prefix => {
            document.getElementById(`${prefix}${idx}`).style.width = "0%";
        });
    }

    function updateLiveMetrics(idx, elapsedMs, tokens) {
        const sec = (elapsedMs / 1000).toFixed(2);
        const tps = elapsedMs > 0 && tokens > 0 ? Math.round(tokens / (elapsedMs / 1000)) : 0;
        document.getElementById(`mTime${idx}`).textContent = `${sec}s`;
        document.getElementById(`mTokens${idx}`).textContent = `${tokens}`;
        document.getElementById(`mSpeed${idx}`).textContent = `${tps} t/s`;
    }

    function setCardState(idx, mode, badgeText, footerText) {
        const badge = document.getElementById(`cardState${idx}`);
        const footer = document.getElementById(`cardFooter${idx}`);
        badge.className = `state-badge ${mode === "streaming" ? "is-streaming" : mode === "complete" ? "is-complete" : mode === "error" ? "is-error" : ""}`;
        badge.textContent = badgeText;
        footer.className = `card-footer ${mode === "complete" ? "is-success" : mode === "error" ? "is-error" : ""}`;
        footer.textContent = footerText;
    }

    function applyFinalOutcomes(result) {
        if (!result || !Array.isArray(result.outcomes)) return;

        const maxTime = Math.max(1, ...result.outcomes.map(o => o.elapsedMilliseconds || 1));
        const maxTokens = Math.max(1, ...result.outcomes.map(o => o.outputTokens || 1));
        const maxCost = Math.max(0.00001, ...result.outcomes.map(o => Number(o.estimatedCostUsd) || 0));
        const maxSpeed = Math.max(1, ...result.outcomes.map(o => o.tokensPerSecond || 1));

        result.outcomes.forEach(outcome => {
            const idx = outcome.targetIndex;
            if (idx !== 0 && idx !== 1) return;

            state.cards[idx].outcome = outcome;
            state.cards[idx].text = outcome.errorMessage ? `Error: ${outcome.errorMessage}` : (outcome.responseText || "");
            state.cards[idx].error = outcome.errorMessage || null;
            renderCardOutput(idx);

            const sec = (outcome.elapsedMilliseconds / 1000).toFixed(2);
            document.getElementById(`cardTimer${idx}`).textContent = `${sec}s`;
            document.getElementById(`mTime${idx}`).textContent = `${sec}s`;
            document.getElementById(`mTokens${idx}`).textContent = `${outcome.outputTokens}`;
            document.getElementById(`mCost${idx}`).textContent = `$${Number(outcome.estimatedCostUsd).toFixed(5)}`;
            document.getElementById(`mSpeed${idx}`).textContent = `${outcome.tokensPerSecond} t/s`;

            document.getElementById(`bTime${idx}`).style.width = `${Math.round((outcome.elapsedMilliseconds / maxTime) * 100)}%`;
            document.getElementById(`bTokens${idx}`).style.width = `${Math.round((outcome.outputTokens / maxTokens) * 100)}%`;
            document.getElementById(`bCost${idx}`).style.width = `${Math.round((Number(outcome.estimatedCostUsd) / maxCost) * 100)}%`;
            document.getElementById(`bSpeed${idx}`).style.width = `${Math.round((outcome.tokensPerSecond / maxSpeed) * 100)}%`;

            if (outcome.errorMessage) {
                setCardState(idx, "error", "Error", outcome.errorMessage);
            } else {
                const kb = (outcome.responseBytes / 1024).toFixed(2);
                setCardState(idx, "complete", "Complete", `✓ Complete · ${outcome.finishReason} · ${kb} KB`);
            }
        });

        renderComparisonSummary(result.outcomes);
    }

    function renderComparisonSummary(outcomes) {
        if (outcomes.length < 2) return;
        const [a, b] = outcomes;

        const maxTime = Math.max(1, a.elapsedMilliseconds, b.elapsedMilliseconds);
        const maxCost = Math.max(0.00001, Number(a.estimatedCostUsd), Number(b.estimatedCostUsd));
        const maxSpeed = Math.max(1, a.tokensPerSecond, b.tokensPerSecond);
        const maxBytes = Math.max(1, a.responseBytes, b.responseBytes);

        setBar("cmpTime", a.elapsedMilliseconds, b.elapsedMilliseconds, maxTime, `${(a.elapsedMilliseconds / 1000).toFixed(2)}s`, `${(b.elapsedMilliseconds / 1000).toFixed(2)}s`);
        setBar("cmpCost", Number(a.estimatedCostUsd), Number(b.estimatedCostUsd), maxCost, `$${Number(a.estimatedCostUsd).toFixed(4)}`, `$${Number(b.estimatedCostUsd).toFixed(4)}`);
        setBar("cmpSpeed", a.tokensPerSecond, b.tokensPerSecond, maxSpeed, `${a.tokensPerSecond} t/s`, `${b.tokensPerSecond} t/s`);
        setBar("cmpSize", a.responseBytes, b.responseBytes, maxBytes, `${a.responseBytes} B`, `${b.responseBytes} B`);

        if (!a.isSuccess || !b.isSuccess) {
            el.summaryText.textContent = "One or both models returned an error. Check the card footer or API key settings.";
            return;
        }

        const faster = a.elapsedMilliseconds <= b.elapsedMilliseconds ? a : b;
        const slower = faster === a ? b : a;
        const speedGap = slower.elapsedMilliseconds > 0
            ? Math.round(((slower.elapsedMilliseconds - faster.elapsedMilliseconds) / slower.elapsedMilliseconds) * 100)
            : 0;

        el.summaryText.textContent =
            `${faster.displayName} responded ${speedGap}% faster (${(faster.elapsedMilliseconds / 1000).toFixed(2)}s vs ${(slower.elapsedMilliseconds / 1000).toFixed(2)}s). ` +
            `Output tokens: ${a.displayName} (${a.outputTokens}) vs ${b.displayName} (${b.outputTokens}).`;
    }

    function setBar(prefix, valA, valB, max, labelA, labelB) {
        document.getElementById(`${prefix}A`).style.width = `${Math.max(4, Math.round((valA / max) * 100))}%`;
        document.getElementById(`${prefix}B`).style.width = `${Math.max(4, Math.round((valB / max) * 100))}%`;
        document.getElementById(`${prefix}ValA`).textContent = labelA;
        document.getElementById(`${prefix}ValB`).textContent = labelB;
    }

    function renderCardOutput(idx) {
        const container = document.getElementById(`cardOutput${idx}`);
        const text = state.cards[idx].text;

        if (!text) {
            container.innerHTML = `<span class="output-placeholder">Run a duel to see ${idx === 0 ? "Model A" : "Model B"} stream live...</span>`;
            return;
        }

        if (!state.diffMode) {
            container.textContent = text;
            return;
        }

        const otherLines = new Set(state.cards[idx === 0 ? 1 : 0].text.split("\n"));
        container.innerHTML = "";
        text.split("\n").forEach(line => {
            const span = document.createElement("span");
            span.textContent = line || " ";
            if (otherLines.has(line)) {
                span.className = "diff-line-same";
            } else {
                span.className = idx === 0 ? "diff-line-unique-a" : "diff-line-unique-b";
            }
            container.appendChild(span);
        });
    }

    function toggleDiff() {
        state.diffMode = !state.diffMode;
        document.querySelectorAll("[data-action='diff']").forEach(btn => {
            btn.classList.toggle("is-active", state.diffMode);
        });
        renderCardOutput(0);
        renderCardOutput(1);
    }

    function bindEvents() {
        document.querySelectorAll(".preset-tab").forEach(btn => {
            btn.addEventListener("click", () => applyPreset(btn.dataset.preset));
        });

        el.promptInput.addEventListener("input", updatePromptCounters);
        el.promptInput.addEventListener("keydown", e => {
            if ((e.ctrlKey || e.metaKey) && e.key === "Enter") {
                e.preventDefault();
                startDuel();
            }
        });

        [el.modelASelect, el.modelBSelect].forEach((sel, idx) => {
            sel.addEventListener("change", () => {
                updateSelectorMeta(idx);
                syncCardHeaders();
            });
        });

        el.runBtn.addEventListener("click", startDuel);
        el.stopBtn.addEventListener("click", stopDuel);
        el.resetBtn.addEventListener("click", resetWorkbench);
        el.toggleGlobalDiffBtn.addEventListener("click", toggleDiff);

        document.querySelectorAll("[data-card]").forEach(btn => {
            btn.addEventListener("click", () => {
                const idx = Number(btn.dataset.card);
                const action = btn.dataset.action;
                const card = state.cards[idx];

                if (action === "copy") {
                    navigator.clipboard.writeText(card.text || "");
                    showToast(`Model ${idx === 0 ? "A" : "B"} response copied.`);
                } else if (action === "diff") {
                    toggleDiff();
                } else if (action === "json") {
                    el.inspectModalTitle.textContent = `Model ${idx === 0 ? "A" : "B"} — Raw JSON`;
                    el.inspectModalContent.textContent = JSON.stringify(card.outcome || { text: card.text }, null, 2);
                    el.inspectModal.classList.add("is-open");
                } else if (action === "fullscreen") {
                    el.inspectModalTitle.textContent = document.getElementById(`cardTitle${idx}`).textContent;
                    el.inspectModalContent.textContent = card.text || "(empty)";
                    el.inspectModal.classList.add("is-open");
                }
            });
        });

        el.shareReportBtn.addEventListener("click", () => {
            if (!state.lastResult) {
                showToast("Run a duel first to copy a share report.");
                return;
            }
            const [a, b] = state.lastResult.outcomes;
            const md = [
                `## ModelDuel Comparison`,
                `**Prompt:** ${state.lastResult.prompt}`,
                ``,
                `| Model | Time | Tokens | Cost | Speed |`,
                `|---|---|---|---|---|`,
                `| ${a.displayName} | ${(a.elapsedMilliseconds / 1000).toFixed(2)}s | ${a.outputTokens} | $${Number(a.estimatedCostUsd).toFixed(5)} | ${a.tokensPerSecond} t/s |`,
                `| ${b.displayName} | ${(b.elapsedMilliseconds / 1000).toFixed(2)}s | ${b.outputTokens} | $${Number(b.estimatedCostUsd).toFixed(5)} | ${b.tokensPerSecond} t/s |`
            ].join("\n");
            navigator.clipboard.writeText(md);
            showToast("Markdown comparison report copied to clipboard!");
        });

        // Modals
        el.apiKeysBtn.addEventListener("click", () => {
            el.openaiKeyInput.value = state.apiKeys.openai || "";
            el.geminiKeyInput.value = state.apiKeys.gemini || "";
            el.apiKeysModal.classList.add("is-open");
        });

        document.getElementById("saveApiKeysBtn").addEventListener("click", () => {
            saveApiKeys({
                openai: el.openaiKeyInput.value.trim(),
                gemini: el.geminiKeyInput.value.trim()
            });
            updateSelectorMeta(0);
            updateSelectorMeta(1);
            el.apiKeysModal.classList.remove("is-open");
            showToast("API keys saved in browser localStorage.");
        });

        document.getElementById("clearApiKeysBtn").addEventListener("click", () => {
            saveApiKeys({});
            el.openaiKeyInput.value = "";
            el.geminiKeyInput.value = "";
            updateSelectorMeta(0);
            updateSelectorMeta(1);
            showToast("API keys cleared.");
        });

        el.historyBtn.addEventListener("click", async () => {
            const entries = (await loadHistoryStats()) || [];
            el.historyList.innerHTML = entries.length === 0
                ? `<div class="output-placeholder">No runs recorded in this session yet.</div>`
                : "";

            entries.forEach(entry => {
                const item = document.createElement("div");
                item.className = "history-item";
                const names = entry.result.outcomes.map(o => o.displayName).join(" vs ");
                item.innerHTML = `<strong>${names}</strong><div class="selector-meta">${entry.result.prompt.slice(0, 110)} · $${Number(entry.totalCostUsd).toFixed(5)}</div>`;
                item.addEventListener("click", () => {
                    el.promptInput.value = entry.result.prompt;
                    updatePromptCounters();
                    state.lastResult = entry.result;
                    applyFinalOutcomes(entry.result);
                    el.historyModal.classList.remove("is-open");
                });
                el.historyList.appendChild(item);
            });

            el.historyModal.classList.add("is-open");
        });

        document.querySelectorAll("[data-close-modal]").forEach(btn => {
            btn.addEventListener("click", () => {
                document.getElementById(btn.dataset.closeModal).classList.remove("is-open");
            });
        });

        document.querySelectorAll(".modal-backdrop").forEach(backdrop => {
            backdrop.addEventListener("click", e => {
                if (e.target === backdrop) backdrop.classList.remove("is-open");
            });
        });
    }

    init();
})();
