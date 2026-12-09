const KEY_KEY = 'hth.adminKey';
const REFRESH_MS = 5000;
const KEY_HEADER = document.body.dataset.keyHeader;

const form = document.getElementById('key-form');
const errorEl = document.getElementById('key-error');
const signOutEl = document.getElementById('sign-out');
const statusEl = document.getElementById('status');
const clearErrorEl = document.getElementById('clear-error');
const waitingSection = document.getElementById('waiting-section');
const waitingTable = document.getElementById('waiting');
const waitingEmpty = document.getElementById('waiting-empty');
const teamsSection = document.getElementById('teams-section');
const teamsTable = document.getElementById('teams');
const teamsEmpty = document.getElementById('teams-empty');

let timer = null;
// Only the newest request may render; an older reply is stale.
let request = 0;
// Gates with a clear in flight, so a refresh cannot offer the same button again.
const clearing = new Set();

// Session storage, so the key does not outlive the tab on a laptop that is not the organiser's.
function read() {
  try { return sessionStorage.getItem(KEY_KEY); } catch { return null; }
}

function write(value) {
  try {
    if (value === null) sessionStorage.removeItem(KEY_KEY);
    else sessionStorage.setItem(KEY_KEY, value);
  } catch { /* storage unavailable: the key lasts for this page only */ }
}

// A request header cannot carry anything else, and fetch reports it as a network failure.
function sendable(key) {
  return key.length > 0 && [...key].every(ch => ch >= ' ' && ch <= '~');
}

let adminKey = read();

function cell(text, className) {
  const td = document.createElement('td');
  td.textContent = text;
  if (className) td.className = className;
  return td;
}

function waited(since) {
  if (!since) return 'waiting';
  const minutes = Math.max(0, Math.floor((Date.now() - new Date(since).getTime()) / 60000));
  return minutes < 1 ? 'under 1 min' : `${minutes} min`;
}

function setStatus(message) {
  statusEl.textContent = message ?? '';
  statusEl.hidden = !message;
}

// Kept apart from the poll status, which every refresh rewrites.
function setClearError(message) {
  clearErrorEl.textContent = message ?? '';
  clearErrorEl.hidden = !message;
}

function showForm(message) {
  request++;
  clearTimeout(timer);
  timer = null;
  adminKey = null;
  write(null);
  setStatus(null);
  setClearError(null);
  form.hidden = false;
  signOutEl.hidden = true;
  waitingSection.hidden = true;
  teamsSection.hidden = true;
  errorEl.textContent = message ?? '';
  errorEl.hidden = !message;
}

function render(data) {
  form.hidden = true;
  signOutEl.hidden = false;
  waitingSection.hidden = false;
  teamsSection.hidden = false;

  waitingTable.tBodies[0].replaceChildren(...data.waiting.map(team => {
    const row = document.createElement('tr');
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'clear';
    button.textContent = 'Clear gate';
    button.disabled = clearing.has(`${team.teamName}/${team.round}`);
    button.setAttribute('aria-label', `Clear round ${team.round} gate for ${team.teamName}`);
    button.addEventListener('click', () => clearGate(team, button));
    const action = document.createElement('td');
    action.className = 'action';
    action.append(button);
    row.append(
      cell(team.teamName, 'team'),
      cell(`round ${team.round}`),
      cell(team.next),
      cell(waited(team.waitingSince)),
      action);
    return row;
  }));
  waitingTable.hidden = data.waiting.length === 0;
  waitingEmpty.hidden = data.waiting.length > 0;

  teamsTable.tBodies[0].replaceChildren(...data.teams.map(team => {
    const row = document.createElement('tr');
    row.append(
      cell(team.teamName, 'team'),
      cell(team.current === 'santa' ? 'Found Santa' : team.current),
      cell(team.clearedRounds.length ? team.clearedRounds.join(', ') : '—'));
    return row;
  }));
  teamsTable.hidden = data.teams.length === 0;
  teamsEmpty.hidden = data.teams.length > 0;
}

function send(path, method) {
  return fetch(path, { method, headers: { [KEY_HEADER]: adminKey }, cache: 'no-store' });
}

async function refresh() {
  clearTimeout(timer);
  if (!adminKey) {
    showForm();
    return;
  }
  const mine = ++request;
  let response;
  let data = null;
  try {
    response = await send('/admin/teams', 'GET');
    if (response.ok) data = await response.json();
  } catch {
    response = null;
  }
  if (mine !== request) return null;
  if (response?.status === 401) {
    showForm('Key not recognised');
    return null;
  }
  if (response?.status === 404) {
    showForm('Admin is off on this server: no organiser key is set.');
    return null;
  }
  if (data) {
    setStatus(null);
    render(data);
  } else {
    signOutEl.hidden = false;
    setStatus(response ? `Could not load teams (HTTP ${response.status}), retrying` : 'Server unreachable, retrying');
  }
  timer = setTimeout(refresh, REFRESH_MS);
  return data;
}

async function clearGate(team, button) {
  if (!confirm(`Clear round ${team.round} for ${team.teamName}? They can start ${team.next}.`)) return;
  const gate = `${team.teamName}/${team.round}`;
  setClearError(null);
  clearing.add(gate);
  button.disabled = true;
  let response = null;
  try {
    response = await send(`/admin/teams/${encodeURIComponent(team.teamName)}/gates/${team.round}`, 'POST');
  } catch { /* reported below */ }
  clearing.delete(gate);
  const data = await refresh();
  // 409 means someone else cleared it first, and 401 has already brought the key form back.
  if (response?.ok || response?.status === 409 || response?.status === 401) return;
  // The reply can be lost after the server cleared the gate: trust the list, not the reply.
  if (data && !data.waiting.some(w => w.teamName === team.teamName && w.round === team.round)) return;
  setClearError(response
    ? `Could not clear the gate for ${team.teamName} (HTTP ${response.status}). Try again.`
    : `Could not reach the server to clear the gate for ${team.teamName}. Try again.`);
}

form.addEventListener('submit', e => {
  e.preventDefault();
  const typed = String(new FormData(form).get('adminKey')).trim();
  if (!sendable(typed)) {
    errorEl.textContent = 'That key has a character that cannot be sent. Type it again.';
    errorEl.hidden = false;
    return;
  }
  adminKey = typed;
  write(adminKey);
  form.reset();
  refresh();
});

signOutEl.addEventListener('click', () => showForm());

refresh();
