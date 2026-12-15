/* Technician sign-in + dashboard. Talks to /api/technicians/login and /api/technician/me */
const $ = id => document.getElementById(id);
const loginCard = $('loginCard'), accountCard = $('accountCard'), errorBox = $('loginError');
let refreshTimer = null;

function esc(v) {
  return String(v == null ? '' : v).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}

function showLogin(message) {
  clearInterval(refreshTimer);
  accountCard.hidden = true;
  loginCard.hidden = false;
  errorBox.textContent = message || '';
  errorBox.style.display = message ? 'block' : 'none';
}

function renderJobs(jobs) {
  const list = $('jobsList');
  if (!jobs.length) {
    list.innerHTML = '<p class="login-note">No repair requests yet. New requests assigned to you will appear here.</p>';
    return;
  }
  list.innerHTML = jobs.map(({ ticket: t, isNew }) => `
    <article class="job-card${isNew ? ' job-new' : ''}">
      <div class="job-head">
        <strong>${esc(t.id)}</strong>
        ${isNew ? '<span class="badge-new">NEW</span>' : ''}
        <span class="job-tag">${t.techAutoAssigned ? 'Auto-assigned' : 'Chosen by customer'}</span>
        <span class="job-status">${esc(t.status)}</span>
      </div>
      <p class="job-line"><strong>${esc(t.deviceType)}</strong> &middot; ${esc(t.deviceModel)} &middot; ${esc(t.issueLabel)} &middot; ${esc(t.urgency)}</p>
      <p class="job-desc">${esc(t.description)}</p>
      <p class="job-meta">Customer: ${esc(t.customerName)} &middot; ${t.customerPhone ? `<a href="tel:${esc(t.customerPhone)}">${esc(t.customerPhone)}</a> &middot; ` : ''}<a href="mailto:${esc(t.customerEmail)}">${esc(t.customerEmail)}</a> &middot; ${esc(new Date(t.submittedAt).toLocaleString('en-IN'))}</p>
      ${t.customerAddress ? `<p class="job-meta">Address: ${esc(t.customerAddress)}</p>` : ''}
    </article>`).join('');
}

function showAccount(data) {
  const p = data.technician;
  loginCard.hidden = true;
  accountCard.hidden = false;
  $('acctName').textContent = p.name;
  $('acctPhone').textContent = p.phone;
  $('acctArea').textContent = p.area;
  $('acctService').textContent = (p.services || []).join(', ');
  $('acctAddress').textContent = p.address || 'Not provided';
  $('acctDetails').textContent = p.details || 'Not provided';

  const banner = $('newJobsBanner');
  banner.hidden = !data.unreadCount;
  banner.textContent = data.unreadCount
    ? `You have ${data.unreadCount} new repair request${data.unreadCount === 1 ? '' : 's'}.`
    : '';
  renderJobs(data.jobs || []);
}

async function loadAccount() {
  try {
    const data = await fetchTechnicianMeApi();
    showAccount(data);
    if (data.unreadCount) await markTechnicianJobsSeenApi();
    return true;
  } catch (err) {
    if (err.status === 401) {
      clearTechToken();
      showLogin('Your session ended. Please sign in again.');
    } else if (accountCard.hidden) {
      showLogin(err.message);
    }
    return false;
  }
}

function startAccount() {
  clearInterval(refreshTimer);
  refreshTimer = setInterval(loadAccount, 60000); // pick up new requests while the page stays open
}

$('techLoginForm').addEventListener('submit', async e => {
  e.preventDefault();
  const btn = e.target.querySelector('button[type="submit"]');
  const phone = $('loginPhone').value.trim();
  const password = $('loginPassword').value;
  if (!phone || !password) { showLogin('Enter your phone number and password.'); return; }
  btn.disabled = true;
  try {
    const res = await technicianLoginApi(phone, password);
    setTechToken(res.token);
    $('loginPassword').value = '';
    if (await loadAccount()) startAccount();
  } catch (err) {
    showLogin(err.message);
  } finally {
    btn.disabled = false;
  }
});

$('logoutBtn').addEventListener('click', () => { clearTechToken(); showLogin(); });

$('removeListingBtn').addEventListener('click', async () => {
  if (!confirm('Remove your listing from the directory? Your open requests will go back to unassigned. This cannot be undone.')) return;
  try {
    await deleteTechnicianAccountApi();
    clearTechToken();
    showLogin('Your listing was removed.');
  } catch (err) {
    showLogin(err.message);
  }
});

if (getTechToken()) {
  loadAccount().then(ok => { if (ok) startAccount(); });
} else {
  showLogin();
}
