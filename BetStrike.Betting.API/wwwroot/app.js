const el = (id) => document.getElementById(id);

const storage = {
  get token() { return localStorage.getItem("betstrike.token") || ""; },
  set token(v) { if (!v) localStorage.removeItem("betstrike.token"); else localStorage.setItem("betstrike.token", v); },
  get username() { return localStorage.getItem("betstrike.username") || ""; },
  set username(v) { if (!v) localStorage.removeItem("betstrike.username"); else localStorage.setItem("betstrike.username", v); },
};

let isLoadingGames = false;
let lastGamesSignature = "";
let lastBetsSignature = "";
let gamesPollTimer = null;
let betsPollTimer = null; 
let previousGamesByCode = new Map();
let seenGoalEventIdsByCode = new Map(); 
let simEvents = [];
let selectedGameCode = null;
let stonksChart = null; 

function formatNow() {
  return new Date().toLocaleTimeString();
}

function addSimEvent(kind, message) {
  simEvents.unshift({ kind, message, at: formatNow() });
  if (simEvents.length > 120) simEvents = simEvents.slice(0, 120);
  renderSimFeed();
}

function renderSimFeed() {
  const feed = el("simFeed");
  if (!feed) return;
  if (simEvents.length === 0) {
    feed.innerHTML = '<div class="simLine">[--:--:--] A aguardar início da simulação...</div>';
    return;
  }

  let eventsToShow = simEvents;
  if (selectedGameCode) {
    eventsToShow = simEvents.filter(ev => ev.message.includes(selectedGameCode));
  }

  feed.innerHTML = eventsToShow
    .map((ev) => `<div class="simLine ${ev.kind}">[${ev.at}] ${ev.message}</div>`)
    .join("");
}

function gameCode(g) { return (g.codigo_Jogo ?? g.Codigo_Jogo ?? "").toString(); }
function gameState(g) { return Number(g.estado_Jogo ?? g.Estado_Jogo ?? 0); }
function gameScoreHome(g) { const v = g.golos_Casa ?? g.Golos_Casa; return v == null ? null : Number(v); }
function gameScoreAway(g) { const v = g.golos_Fora ?? g.Golos_Fora; return v == null ? null : Number(v); }
function gameTeams(g) {
  const casa = g.equipa_Casa ?? g.Equipa_Casa ?? "Casa";
  const fora = g.equipa_Fora ?? g.Equipa_Fora ?? "Fora";
  return `${casa} vs ${fora}`;
}

function updateLiveBar(games) {
  const statusEl = el("liveStatus");
  const countsEl = el("liveCounts");
  const updatedEl = el("liveUpdatedAt");
  if (!statusEl || !countsEl || !updatedEl) return;

  const counts = { agendado: 0, emCurso: 0, finalizado: 0, outros: 0 };
  for (const g of games) {
    const st = gameState(g);
    if (st === 1) counts.agendado++;
    else if (st === 2) counts.emCurso++;
    else if (st === 3) counts.finalizado++;
    else counts.outros++;
  }

  const running = counts.emCurso > 0;
  statusEl.textContent = running ? "Simulação: em curso" : "Simulação: sem jogos em curso";
  statusEl.classList.remove("running", "idle");
  statusEl.classList.add(running ? "running" : "idle");

  const outrosPart = counts.outros > 0 ? ` | Outros: ${counts.outros}` : "";
  countsEl.textContent = `Agendado: ${counts.agendado} | Em curso: ${counts.emCurso} | Finalizado: ${counts.finalizado}${outrosPart}`;
  updatedEl.textContent = `Última atualização: ${new Date().toLocaleTimeString()}`;
}

function currentRoute() { return (location.hash || "#games").replace("#", ""); }

function stopGamesPolling() {
  if (gamesPollTimer) {
    clearInterval(gamesPollTimer);
    gamesPollTimer = null;
  }
}

function startGamesPolling() {
  if (gamesPollTimer) return;
  gamesPollTimer = setInterval(() => {
    if (document.hidden) return;
    if (currentRoute() !== "games") return;
    if (!isAuthed()) return;
    loadGames();
  }, 2000); 
}

function stopBetsPolling() {
  if (betsPollTimer) {
    clearInterval(betsPollTimer);
    betsPollTimer = null;
  }
}

function startBetsPolling() {
  if (betsPollTimer) return;
  betsPollTimer = setInterval(() => {
    if (document.hidden) return;
    if (currentRoute() !== "bets") return;
    if (!isAuthed()) return;
    loadBets();
    loadWallet(); 
  }, 3000); 
}

function fmtEstado(estado) {
  const num = Number(estado); 
  if (num === 1) return "Agendado";
  if (num === 2) return "Em curso";
  if (num === 3) return "Finalizado";
  if (num === 4) return "Cancelado";
  if (num === 5) return "Adiado";
  return `Estado ${estado}`;
}

function fmtWinner(g) {
  const estado = g.estado_Jogo ?? g.Estado_Jogo;
  const gc = g.golos_Casa ?? g.Golos_Casa;
  const gf = g.golos_Fora ?? g.Golos_Fora;
  if (estado !== 3 || gc == null || gf == null) return "";
  const casa = g.equipa_Casa ?? g.Equipa_Casa ?? "";
  const fora = g.equipa_Fora ?? g.Equipa_Fora ?? "";
  if (gc === gf) return "Vencedor: Empate";
  return `Vencedor: ${(gc > gf ? casa : fora) || (gc > gf ? "Casa" : "Fora")}`;
}

function setMsg(text, kind = "info") {
  const box = el("betMsg");
  box.textContent = text || "";
  box.className = `msg ${kind}`.trim();
}

function setAuthMsg(text, kind = "info") {
  const box = el("authMsg");
  if (!box) return;
  box.textContent = text || "";
  box.className = `msg ${kind}`.trim();
}

function setRegMsg(text, kind = "info") {
  const box = el("regMsg");
  if (!box) return;
  box.textContent = text || "";
  box.className = `msg ${kind}`.trim();
}

function setCtrlMsg(text, kind = "info") {
  const box = el("ctrlMsg");
  if (!box) return;
  box.textContent = text || "";
  box.className = `msg ${kind}`.trim();
}

function authHeaders() {
  const h = { Accept: "application/json" };
  if (storage.token) h.Authorization = `Bearer ${storage.token}`;
  return h;
}

function isAuthed() { return !!storage.token; }

function show(route) {
  const pages = { login: "pageLogin", register: "pageRegister", games: "pageGames", createGame: "pageCreateGame", bets: "pageBets", wallet: "pageWallet", history: "pageHistory" };
  for (const id of Object.values(pages)) el(id).classList.add("hidden");
  el(pages[route] || pages.games).classList.remove("hidden");

  document.querySelectorAll(".tab").forEach((b) => {
    b.classList.toggle("active", b.dataset.route === route);
  });
}

function go(route) { location.hash = `#${route}`; }

async function handleTransaction(type, amount, msgId) {
  const msgBox = el(msgId);
  msgBox.textContent = "A processar...";
  msgBox.className = "msg info";
  
  try {
    const res = await fetch(`/api/Wallet/${type}`, {
      method: "POST",
      headers: { "Content-Type": "application/json", ...authHeaders() },
      body: JSON.stringify({ amount: Number(amount) })
    });
    
    const data = await res.json().catch(() => ({}));
    if (!res.ok) throw new Error(data?.erro || `Erro (${res.status})`);
    
    msgBox.textContent = data.mensagem || "Sucesso.";
    msgBox.className = "msg ok";
    
    await loadWallet(); 
  } catch(e) {
    msgBox.textContent = e.message;
    msgBox.className = "msg err";
  }
}

if (el("depositForm")) {
  el("depositForm").onsubmit = (ev) => {
    ev.preventDefault();
    handleTransaction("deposit", el("depositAmount").value, "depositMsg");
  };
}

if (el("withdrawForm")) {
  el("withdrawForm").onsubmit = (ev) => {
    ev.preventDefault();
    handleTransaction("withdraw", el("withdrawAmount").value, "withdrawMsg");
  };
}

function syncUserUi() {
  el("userLabel").textContent = isAuthed() ? storage.username || "Autenticado" : "Não autenticado";
  el("logout").classList.toggle("hidden", !isAuthed());
  el("goLogin").classList.toggle("hidden", isAuthed());
  el("walletLabel").classList.toggle("hidden", !isAuthed());
  if (!isAuthed()) el("walletLabel").textContent = "Saldo: --";
}

async function loadWallet() {
  if (!isAuthed()) return;
  try {
    const res = await fetch("/api/Wallet/balance", { headers: authHeaders() });
    if (res.status === 401) throw new Error("Faz login para ver o saldo.");
    if (!res.ok) throw new Error(`GET /api/Wallet/balance falhou (${res.status})`);
    const w = await res.json();
    const d = Number(w.saldoDisponivel ?? 0);
    el("walletLabel").textContent = `Saldo: ${d.toFixed(2)} €`;
  } catch (e) {
    el("walletLabel").textContent = "Saldo: --";
  }
}

async function loadGames() {
  const url = `/api/Games`;
  const gamesEl = el("games");
  const emptyEl = el("gamesEmpty");

  if (isLoadingGames) return;
  isLoadingGames = true;

  try {
    const res = await fetch(url, { headers: { Accept: "application/json" } });
    if (!res.ok) throw new Error(`GET /api/Games falhou (${res.status})`);
    const games = await res.json();

    if (!Array.isArray(games) || games.length === 0) {
      gamesEl.innerHTML = "";
      emptyEl.classList.remove("hidden");
      emptyEl.textContent = "Ainda não há jogos.";
      lastGamesSignature = "[]";
      previousGamesByCode = new Map();
      updateLiveBar([]);
      renderSimFeed();
      return;
    }

    gamesEl.innerHTML = "";
    emptyEl.classList.add("hidden");
    updateLiveBar(games);
    renderSimFeed();

    const nextGamesByCode = new Map();
    const runningCodes = [];

    for (const g of games) {
      const code = gameCode(g);
      if (selectedGameCode && code !== selectedGameCode) continue;

      const card = document.createElement("div");
      card.className = "card";

      const prev = previousGamesByCode.get(code);
      const currState = gameState(g);

      const changed = !!prev && (gameState(prev) !== currState || gameScoreHome(prev) !== gameScoreHome(g) || gameScoreAway(prev) !== gameScoreAway(g));
      if (changed) card.classList.add("changed");

      if (prev) {
        if ((gameState(prev) === 1 && currState === 2) || (gameState(prev) === 3 && currState === 2)) {
          addSimEvent("start", `🔈 [APITO INICIAL] ${code} (${gameTeams(g)}) arrancou!`);
        }
        if (gameState(prev) === 2 && currState === 3) {
          addSimEvent("final", `🏁 [APITO FINAL] ${code} terminou: ${gameScoreHome(g) ?? 0} - ${gameScoreAway(g) ?? 0}`);
          if (isAuthed()) {
            setTimeout(() => {
              loadWallet();
              if (currentRoute() === "bets") loadBets(); 
            }, 1000); 
          }
        }
      }

      if (currState === 2) runningCodes.push(code);

      const dataJogo = g.data_Jogo ?? g.Data_Jogo;
      const horaInicio = g.hora_Inicio ?? g.Hora_Inicio;
      let dataStr = "";
      let horaStr = "";
      if (dataJogo) {
        const d = new Date(dataJogo);
        dataStr = d.toLocaleDateString();
      }
      if (horaInicio) {
        horaStr = horaInicio.toString().substring(0,5);
      }

      // --- NOVA LÓGICA DAS ODDS ---
      const hash = code.split('').reduce((a, b) => a + b.charCodeAt(0), 0);
      const oddCasa = (1.5 + (hash % 15) / 10).toFixed(2);
      const oddEmpate = (2.5 + (hash % 10) / 10).toFixed(2);
      const oddFora = (1.8 + (hash % 20) / 10).toFixed(2);

      const isFinished = currState === 3 || currState === 4 || currState === 5;

      card.innerHTML = `
        <div class="meta" style="margin-top:0; margin-bottom: 8px;">
          <span class="code">${code}</span>
          <span class="pill ${currState === 2 ? 'live' : ''}">${fmtEstado(g.estado_Jogo ?? g.Estado_Jogo)}</span>
        </div>
        
        <div class="teams">${g.equipa_Casa ?? g.Equipa_Casa ?? ""} <span class="vs">vs</span> ${g.equipa_Fora ?? g.Equipa_Fora ?? ""}</div>
        
        <div class="meta">
          <span class="score">${(g.golos_Casa ?? g.Golos_Casa ?? "-")} - ${(g.golos_Fora ?? g.Golos_Fora ?? "-")}</span>
          <div class="muted">${dataStr} ${horaStr && horaStr !== '00:00' ? horaStr : ''}</div>
        </div>
        <div class="muted hint">${fmtWinner(g)}</div>

        ${!isFinished ? `
        <div class="odds-row">
          <div class="odd-btn" onclick="selectBet('${code}', 'CASA'); event.stopPropagation();" title="Apostar na equipa da Casa">
            <span class="odd-label">1</span>
            <span class="odd-value">${oddCasa}</span>
          </div>
          <div class="odd-btn" onclick="selectBet('${code}', 'EMPATE'); event.stopPropagation();" title="Apostar no Empate">
            <span class="odd-label">X</span>
            <span class="odd-value">${oddEmpate}</span>
          </div>
          <div class="odd-btn" onclick="selectBet('${code}', 'FORA'); event.stopPropagation();" title="Apostar na equipa de Fora">
            <span class="odd-label">2</span>
            <span class="odd-value">${oddFora}</span>
          </div>
        </div>
        ` : ''}

        <button class="simBtn" onclick="viewGameSimulation('${code}'); event.stopPropagation();" style="width: 100%; margin-top: 12px;">Ver Simulação Completa</button>
      `;

      card.addEventListener("click", () => {
        el("codigoJogo").value = code;
        el("ctrlCodigoJogo").value = code;
        el("codigoJogo").focus();
      });
      gamesEl.appendChild(card);
      nextGamesByCode.set(code, g);
    }

    previousGamesByCode = nextGamesByCode;
    await syncGoalEvents(runningCodes, nextGamesByCode);

    if (selectedGameCode) {
      await loadGameEvents(selectedGameCode);
    }
  } catch (e) {
    emptyEl.classList.remove("hidden");
    emptyEl.textContent = `Erro a carregar jogos: ${e.message}`;
  } finally {
    isLoadingGames = false;
  }
}

async function syncGoalEvents(runningCodes, gamesByCode) {
  for (const code of runningCodes) {
    try {
      const res = await fetch(`/api/Games/${encodeURIComponent(code)}/eventos`, { headers: { Accept: "application/json" } });
      if (!res.ok) continue;

      const events = await res.json();
      if (!Array.isArray(events) || events.length === 0) continue;

      const seen = seenGoalEventIdsByCode.get(code) ?? new Set();
      const sorted = [...events].sort((a, b) => (a.minuto ?? a.Minuto ?? 0) - (b.minuto ?? b.Minuto ?? 0));
      let home = 0;
      let away = 0;

      for (const ev of sorted) {
        const tipo = (ev.tipo_Evento ?? ev.Tipo_Evento ?? "").toString().toUpperCase();

        const id = (ev.id ?? ev.Id)?.toString();
        if (!id || seen.has(id)) continue;
        seen.add(id);

        const minuto = ev.minuto ?? ev.Minuto ?? "?";
        const descricao = ev.descricao ?? ev.Descricao ?? "";

      if (tipo === "GOLO") {
          const equipa = (ev.equipa ?? ev.Equipa ?? "").toString();
          if (/casa/i.test(equipa)) home++;
          else if (/fora/i.test(equipa)) away++;
          addSimEvent("golo", `⚽ [GOLO ${minuto}'] ${code} -> ${home} - ${away} (${descricao})`);
      } else if (tipo === "RESUMO") {
          const m = descricao.match(/(\d+)\s*-\s*(\d+)/);
          if (m) {
            home = Number(m[1]);
            away = Number(m[2]);
          }
          addSimEvent("status", `[RESUMO ${minuto}'] ${code} -> ${descricao}`);
      } else if (tipo === "CARTÃO AMARELO" || tipo === "CANTO") {
          const icone = tipo === "CANTO" ? "🚩" : "🟨";
          addSimEvent("aviso", `${icone} [${tipo} ${minuto}'] ${code}: ${descricao}`);
      }
      }
      seenGoalEventIdsByCode.set(code, seen);
    } catch { }
  }
}

function renderStonksChart(bets) {
  const ctx = el('stonksChart');
  if (!ctx) return;

  const sortedBets = [...bets].reverse();
  const labels = ["Início"];
  const data = [0]; 
  let currentProfit = 0;

  sortedBets.forEach((b) => {
    if (b.estado === 2) currentProfit += b.valor; 
    else if (b.estado === 3) currentProfit -= b.valor; 
    
    labels.push(`Aposta #${b.id}`);
    data.push(currentProfit);
  });

  if (stonksChart) stonksChart.destroy();

  const isProfit = currentProfit >= 0;
  const mainColor = isProfit ? '#3ddc97' : '#ff5c7a';
  const gradientTop = isProfit ? 'rgba(61,220,151,0.5)' : 'rgba(255,92,122,0.5)';

  const gradient = ctx.getContext('2d').createLinearGradient(0, 0, 0, 300);
  gradient.addColorStop(0, gradientTop);
  gradient.addColorStop(1, 'rgba(0,0,0,0)');

  stonksChart = new Chart(ctx, {
    type: 'line',
    data: {
      labels: labels,
      datasets: [{
        label: 'Lucro/Prejuízo Líquido (€)',
        data: data,
        borderColor: mainColor,
        backgroundColor: gradient,
        borderWidth: 2,
        tension: 0.3,
        fill: true,
        pointBackgroundColor: '#101a33',
        pointBorderColor: mainColor,
        pointRadius: 4
      }]
    },
    options: {
      responsive: true,
      maintainAspectRatio: false,
      color: '#e8ecff',
      scales: {
        x: { grid: { color: 'rgba(34,48,90,.3)' }, ticks: { color: '#9aa6d6' } },
        y: { grid: { color: 'rgba(34,48,90,.3)' }, ticks: { color: '#9aa6d6' } }
      },
      plugins: { legend: { display: false } }
    }
  });
}

async function loadBets() {
  try {
    const res = await fetch("/api/Bets", { headers: authHeaders() });
    if (res.status === 401) throw new Error("Faz login para ver as tuas apostas.");
    if (!res.ok) throw new Error(`GET /api/Bets falhou (${res.status})`);
    
    const bets = await res.json();
    if (!Array.isArray(bets)) throw new Error("Formato inválido");

    const sortedBets = [...bets].sort((a, b) => a.id - b.id);
    const signature = sortedBets.map(b => `${b.id}-${b.estado}`).join("|");

    if (signature === lastBetsSignature) return; 
    lastBetsSignature = signature;

    renderStonksChart(bets);

    if (bets.length === 0) {
      el("bets").innerHTML = `<div class="muted">Ainda não há apostas.</div>`;
      return;
    }

    const rows = bets
      .map(
        (b) => `
        <div class="tr">
          <div class="td mono">#${b.id}</div>
          <div class="td mono">${b.codigo_Jogo}</div>
          <div class="td">${b.tipo_Aposta}</div>
          <div class="td" style="color: ${b.estado===2?'var(--ok)':b.estado===3?'var(--err)':b.estado===4?'var(--info)':''}">${b.estado === 2 ? "Ganha" : b.estado === 3 ? "Perdida" : b.estado === 4 ? "Reembolsada" : "Pendente"}</div>
          <div class="td right">${Number(b.valor).toFixed(2)} €</div>
          <div class="td muted right">${new Date(b.criada_Em).toLocaleString()}</div>
        </div>`
      )
      .join("");

    el("bets").innerHTML = `
      <div class="thead tr">
        <div class="td">ID</div>
        <div class="td">Jogo</div>
        <div class="td">Tipo</div>
        <div class="td">Estado</div>
        <div class="td right">Valor</div>
        <div class="td right">Criada</div>
      </div>
      ${rows}
    `;
  } catch (e) {
    if (lastBetsSignature === "error") return;
    lastBetsSignature = "error";
    el("bets").innerHTML = `<div class="muted">Erro a carregar apostas: ${e.message}</div>`;
  }
}

async function createBet(payload) {
  const res = await fetch("/api/Bets", {
    method: "POST",
    headers: { "Content-Type": "application/json", ...authHeaders() },
    body: JSON.stringify(payload),
  });
  const data = await res.json().catch(() => ({}));
  if (!res.ok) {
    const msg = data?.erro || data?.title || `Erro (${res.status})`;
    throw new Error(msg);
  }
  return data;
}

async function updateGame(codigoJogo, novoEstado, golosCasa, golosFora) {
  const payload = {
    novo_Estado: Number(novoEstado),
    golos_Casa: Number.isFinite(golosCasa) ? golosCasa : null,
    golos_Fora: Number.isFinite(golosFora) ? golosFora : null,
  };
  const dataInput = el("ctrlDataJogo");
  const horaInput = el("ctrlHoraInicio");
  if (dataInput && dataInput.value) payload.data_Jogo = dataInput.value;
  if (horaInput && horaInput.value) payload.hora_Inicio = horaInput.value;
  const res = await fetch(`/api/Games/${encodeURIComponent(codigoJogo)}`, {
    method: "PUT",
    headers: { "Content-Type": "application/json", ...authHeaders() },
    body: JSON.stringify(payload),
  });
  const data = await res.json().catch(() => ({}));
  if (!res.ok) throw new Error(data?.erro || data?.title || `Erro (${res.status})`);
  return data;
}

async function login(username, password) {
  const res = await fetch("/api/Auth/login", {
    method: "POST",
    headers: { "Content-Type": "application/json", Accept: "application/json" },
    body: JSON.stringify({ username, password }),
  });
  const data = await res.json().catch(() => ({}));
  if (!res.ok) throw new Error(data?.erro || `Erro (${res.status})`);
  storage.token = data.token;
  storage.username = data?.user?.username || username;
  syncUserUi();
  await loadWallet();
}

async function register(username, password) {
  const res = await fetch("/api/Auth/register", {
    method: "POST",
    headers: { "Content-Type": "application/json", Accept: "application/json" },
    body: JSON.stringify({ username, password }),
  });
  const data = await res.json().catch(() => ({}));
  if (!res.ok) throw new Error(data?.erro || `Erro (${res.status})`);
  storage.token = data.token;
  storage.username = data?.user?.username || username;
  syncUserUi();
  await loadWallet();
}

function logout() {
  stopGamesPolling();
  stopBetsPolling(); 
  lastGamesSignature = "";
  lastBetsSignature = "";
  storage.token = "";
  storage.username = "";
  syncUserUi();
  go("login");
}

el("refreshGames").addEventListener("click", loadGames);
el("refreshBets").addEventListener("click", loadBets);
el("goLogin").addEventListener("click", () => go("login"));
el("logout").addEventListener("click", logout);
el("goRegister").addEventListener("click", () => go("register"));
el("goBackLogin").addEventListener("click", () => go("login"));

document.querySelectorAll(".tab").forEach((b) => {
  b.addEventListener("click", () => go(b.dataset.route));
});

el("loginForm").addEventListener("submit", async (ev) => {
  ev.preventDefault();
  setAuthMsg("");
  try {
    await login(el("loginUser").value.trim(), el("loginPass").value);
    setAuthMsg("Login feito.", "ok");
    go("games");
  } catch (e) {
    setAuthMsg(e.message, "err");
  }
});

el("registerForm").addEventListener("submit", async (ev) => {
  ev.preventDefault();
  setRegMsg("");
  try {
    await register(el("regUser").value.trim(), el("regPass").value);
    setRegMsg("Conta criada.", "ok");
    go("games");
  } catch (e) {
    setRegMsg(e.message, "err");
  }
});

el("betForm").addEventListener("submit", async (ev) => {
  ev.preventDefault();
  setMsg("");
  const codigo = el("codigoJogo").value.trim();
  const tipo = el("tipoAposta").value;
  const valor = Number(el("valor").value);

  try {
    const created = await createBet({ codigo_Jogo: codigo, tipo_Aposta: tipo, valor });
    setMsg(`Aposta criada (#${created.id})`, "ok");
    await loadWallet();
    await loadBets();
  } catch (e) {
    setMsg(e.message, "err");
  }
});

el("ctrlStart").addEventListener("click", () => {
  el("ctrlEstado").value = "2";
});
el("ctrlFinalize").addEventListener("click", () => {
  el("ctrlEstado").value = "3";
});

el("gameCtrlForm").addEventListener("submit", async (ev) => {
  ev.preventDefault();
  setCtrlMsg("");
  try {
    const codigo = el("ctrlCodigoJogo").value.trim();
    const estado = Number(el("ctrlEstado").value);
    const gcRaw = el("ctrlGolosCasa").value;
    const gfRaw = el("ctrlGolosFora").value;
    const gc = gcRaw === "" ? NaN : Number(gcRaw);
    const gf = gfRaw === "" ? NaN : Number(gfRaw);

    if (estado === 2) {
      simEvents = simEvents.filter(ev => !ev.message.includes(codigo));
      renderSimFeed();
      if (selectedGameCode === codigo) {
        const eventsEl = el("gameEvents");
        if (eventsEl) {
          eventsEl.innerHTML = "<div class='muted'>Simulação reiniciada. A aguardar novos eventos...</div>";
        }
      }
    }

    await updateGame(codigo, estado, gc, gf);
    setCtrlMsg("Atualizado.", "ok");
    await loadGames();
  } catch (e) {
    setCtrlMsg(e.message, "err");
  }
});

el("createGameForm").addEventListener("submit", async (ev) => {
  ev.preventDefault();
  const msgBox = el("createMsg");
  msgBox.textContent = "A criar jogo...";
  msgBox.className = "msg info";

  try {
    const codigo = el("createCodigo").value.trim();
    const data = el("createData").value;
    const hora = el("createHora").value;
    const casa = el("createCasa").value.trim();
    const fora = el("createFora").value.trim();
    const competicao = el("createCompeticao").value.trim();

    const res = await fetch("/api/Games", {
      method: "POST",
      headers: { "Content-Type": "application/json", ...authHeaders() },
      body: JSON.stringify({
        Codigo_Jogo: codigo,
        Data_Jogo: data,
        Hora_Inicio: hora.length === 5 ? hora + ":00" : hora,
        Equipa_Casa: casa,
        Equipa_Fora: fora,
        Tipo_Competicao: competicao
      })
    });

    if (!res.ok) throw new Error(`Erro ${res.status}: ${await res.text()}`);

    const dataRes = await res.json();
    msgBox.textContent = dataRes.mensagem || "Jogo criado com sucesso!";
    msgBox.className = "msg ok";

    el("createGameForm").reset();
    await loadGames();
  } catch (e) {
    msgBox.textContent = e.message;
    msgBox.className = "msg err";
  }
});

function viewGameSimulation(code) {
  selectedGameCode = code;
  el("gamesHeader").innerHTML = `<button onclick="backToAllGames()">← Voltar</button> <h3>Simulação: ${code}</h3>`;
  loadGames();
  renderSimFeed(); 
}

function backToAllGames() {
  selectedGameCode = null;
  el("gamesHeader").innerHTML = "<h3>Jogos</h3>";
  el("gameEvents").innerHTML = "";
  lastGamesSignature = ""; 
  loadGames();
  renderSimFeed(); 
}

async function loadGameEvents(code) {
  const eventsEl = el("gameEvents");
  try {
    const res = await fetch(`/api/Games/${encodeURIComponent(code)}/eventos`, { headers: { Accept: "application/json" } });
    if (!res.ok) throw new Error(`GET /api/Games/.../eventos falhou (${res.status})`);
    const events = await res.json();

    if (!Array.isArray(events) || events.length === 0) {
      eventsEl.innerHTML = "<div class='muted'>Ainda não há eventos neste jogo.</div>";
      return;
    }

    eventsEl.innerHTML = events
      .sort((a, b) => a.minuto - b.minuto)
      .map(ev => `<div class="eventLine">[${ev.minuto}'] ${ev.tipo_Evento}: ${ev.descricao ?? ''}</div>`)
      .join("");
  } catch (e) {
    eventsEl.innerHTML = `<div class="muted">Erro a carregar eventos: ${e.message}</div>`;
  }
}

function handleRoute() {
  const route = currentRoute();
  
  if (!isAuthed() && (route === "games" || route === "bets" || route === "wallet" || route === "history")) {
    stopGamesPolling();
    stopBetsPolling();
    show("login");
    return;
  }

  show(route);
  
  if (route === "games") {
    startGamesPolling();
    loadGames();
  } else {
    stopGamesPolling();
  }
  
  if (route === "bets") { 
    startBetsPolling();
    loadBets(); 
  } else {
    stopBetsPolling();
  }

  if (route === "history") {
    loadHistory();
  }
  
  if (isAuthed()) loadWallet();
}

syncUserUi();
window.addEventListener("hashchange", handleRoute);
document.addEventListener("visibilitychange", () => {
  if (document.hidden) return;
  if (currentRoute() === "games" && isAuthed()) loadGames();
});
handleRoute();

async function loadHistory() {
  const table = el("historyTable");
  try {
    const res = await fetch("/api/Wallet/history", { headers: authHeaders() });
    if (!res.ok) throw new Error("Erro a carregar histórico");
    const trans = await res.json();

    if (!trans || trans.length === 0) {
      table.innerHTML = '<div class="muted">Sem transações ainda.</div>';
      return;
    }

    const dict = { "AP": "Débito de Aposta", "PG": "Pagamento de Prémio", "RE": "Reembolso", "DE": "Depósito", "LV": "Levantamento" };
    
    const rows = trans.map(t => {
        const isNegative = t.tipo === "AP" || t.tipo === "LV";
        const sign = isNegative ? "-" : "+";
        const color = isNegative ? "var(--err)" : "var(--ok)";
        
        const dataFormatada = new Date(t.data).toLocaleString('pt-PT', { 
            day: '2-digit', month: '2-digit', year: 'numeric', 
            hour: '2-digit', minute: '2-digit' 
        });
        
        return `<div class="tr">
            <div class="td">${dict[t.tipo] || t.tipo}</div>
            <div class="td" style="color: ${color}; font-weight: bold;">${sign}${t.valor.toFixed(2)} €</div>
            <div class="td muted right">${dataFormatada}</div>
        </div>`;
    }).join("");

    table.innerHTML = `
      <div class="thead tr">
        <div class="td">Tipo</div>
        <div class="td">Valor</div>
        <div class="td right">Data</div>
      </div>
      ${rows}
    `;
  } catch(e) {
    table.innerHTML = `<div class="muted err">Erro: ${e.message}</div>`;
  }
}
if (el("refreshHistory")) {
  el("refreshHistory").onclick = loadHistory;
}

window.selectBet = function(code, tipo) {
  el("codigoJogo").value = code;
  el("tipoAposta").value = tipo;
  el("valor").focus();
  el("valor").select();
  el("betForm").scrollIntoView({ behavior: 'smooth', block: 'center' });
};