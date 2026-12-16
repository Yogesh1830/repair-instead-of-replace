/* Customer sign-in, registration and account page.
   Talks to /api/customers/register, /api/customers/login and /api/customer/me */
const byId = (id) => document.getElementById(id);

const authCard = byId('authCard');
const accountCard = byId('accountCard');
const authError = byId('authError');
const authNotice = byId('authNotice');
const loginForm = byId('loginForm');
const registerForm = byId('registerForm');
const tabLogin = byId('tabLogin');
const tabRegister = byId('tabRegister');

const params = new URLSearchParams(window.location.search);

// Only allow returning to a page of this site (e.g. repair.html), never an outside address
function getNextPage() {
  const next = params.get('next') || '';
  return /^[a-z0-9-]+\.html$/i.test(next) ? next : '';
}

function showError(box, message) {
  box.textContent = message || '';
  box.style.display = message ? 'block' : 'none';
}

function setTab(which) {
  const isLogin = which === 'login';
  loginForm.hidden = !isLogin;
  registerForm.hidden = isLogin;
  tabLogin.classList.toggle('active', isLogin);
  tabRegister.classList.toggle('active', !isLogin);
  tabLogin.setAttribute('aria-selected', String(isLogin));
  tabRegister.setAttribute('aria-selected', String(!isLogin));
  showError(authError, '');
}

function showAuth(message) {
  accountCard.hidden = true;
  authCard.hidden = false;
  showError(authError, message);
}

function afterAuth() {
  const next = getNextPage();
  if (next) {
    window.location.href = next;
    return;
  }
  loadAccount();
}

/* ---------------- Account view ---------------- */
function renderRequests(list) {
  const box = byId('requestsList');
  if (!list.length) {
    box.innerHTML = '<p class="login-note">You have not submitted any repair requests yet. Use "Submit a repair request" above to send your first one.</p>';
    return;
  }
  box.innerHTML = list.map((t) => `
    <article class="job-card">
      <div class="job-head">
        <strong>${escapeHtml(t.id)}</strong>
        <span class="job-status">${escapeHtml(t.status)}</span>
      </div>
      <p class="job-line"><strong>${escapeHtml(t.deviceType)}</strong> &middot; ${escapeHtml(t.deviceModel)} &middot; ${escapeHtml(t.issueLabel)} &middot; ${escapeHtml(t.urgency)}</p>
      <p class="job-desc">${escapeHtml(t.description)}</p>
      <p class="job-meta">Estimate ${escapeHtml(formatINR(t.estMin))}&ndash;${escapeHtml(formatINR(t.estMax))} &middot; ${escapeHtml(t.technicianName ? 'Technician: ' + t.technicianName : 'Technician not assigned yet')} &middot; ${escapeHtml(new Date(t.submittedAt).toLocaleString('en-IN'))}</p>
    </article>`).join('');
}

function fillProfile(c) {
  byId('acctName').textContent = c.name;
  byId('pfName').value = c.name;
  byId('pfPhone').value = c.phone;
  byId('pfEmail').value = c.email;
  byId('pfAddress').value = c.address;
  byId('pfCity').value = c.city;
  byId('pfPincode').value = c.pincode;
}

async function loadAccount() {
  try {
    const data = await fetchCustomerMeApi();
    setCustomerSession(getCustomerToken(), data.customer.name);
    authCard.hidden = true;
    accountCard.hidden = false;
    fillProfile(data.customer);
    renderRequests(data.requests || []);
    return true;
  } catch (err) {
    if (err.status === 401) {
      clearCustomerSession();
      showAuth('Your session ended. Please sign in again.');
    } else {
      showAuth(err.message);
    }
    return false;
  }
}

/* ---------------- Events ---------------- */
tabLogin.addEventListener('click', () => setTab('login'));
tabRegister.addEventListener('click', () => setTab('register'));
byId('toRegister').addEventListener('click', (e) => { e.preventDefault(); setTab('register'); });
byId('toLogin').addEventListener('click', (e) => { e.preventDefault(); setTab('login'); });

loginForm.addEventListener('submit', async (e) => {
  e.preventDefault();
  const btn = loginForm.querySelector('button[type="submit"]');
  const identifier = byId('loginIdentifier').value.trim();
  const password = byId('loginPassword').value;
  if (!identifier || !password) { showError(authError, 'Enter your mobile number or email, and your password.'); return; }

  btn.disabled = true;
  showError(authError, '');
  try {
    const res = await customerLoginApi(identifier, password);
    setCustomerSession(res.token, res.customer.name);
    byId('loginPassword').value = '';
    afterAuth();
  } catch (err) {
    showError(authError, err.message);
  } finally {
    btn.disabled = false;
  }
});

registerForm.addEventListener('submit', async (e) => {
  e.preventDefault();
  const btn = registerForm.querySelector('button[type="submit"]');
  const payload = {
    name: byId('regName').value.trim(),
    phone: byId('regPhone').value.trim(),
    email: byId('regEmail').value.trim(),
    address: byId('regAddress').value.trim(),
    city: byId('regCity').value.trim(),
    pincode: byId('regPincode').value.trim(),
    password: byId('regPassword').value
  };

  const problems = [];
  if (payload.name.length < 2) problems.push('Enter your full name.');
  const digits = payload.phone.replace(/\D/g, '').slice(-10);
  if (digits.length !== 10 || digits[0] < '6') problems.push('Enter a valid 10-digit mobile number.');
  if (!/^\S+@\S+\.\S+$/.test(payload.email)) problems.push('Enter a valid email address.');
  if (payload.address.length < 5) problems.push('Enter your address.');
  if (payload.city.length < 2) problems.push('Enter your city or locality.');
  if (!/^[1-9][0-9]{5}$/.test(payload.pincode)) problems.push('Enter a valid 6-digit PIN code.');
  if (payload.password.length < 8) problems.push('Password must be at least 8 characters.');
  else if (payload.password !== byId('regPassword2').value) problems.push('The two passwords do not match.');
  if (problems.length) { showError(authError, problems.join(' ')); return; }

  btn.disabled = true;
  showError(authError, '');
  try {
    const res = await customerRegisterApi(payload);
    setCustomerSession(res.token, res.customer.name);
    registerForm.reset();
    afterAuth();
  } catch (err) {
    showError(authError, err.message);
  } finally {
    btn.disabled = false;
  }
});

byId('logoutBtn').addEventListener('click', () => {
  clearCustomerSession();
  window.location.href = 'index.html';
});

byId('profileForm').addEventListener('submit', async (e) => {
  e.preventDefault();
  const btn = byId('profileSaveBtn');
  const profileError = byId('profileError');
  const notice = byId('profileNotice');
  const payload = {
    name: byId('pfName').value.trim(),
    phone: byId('pfPhone').value.trim(),
    email: byId('pfEmail').value.trim(),
    address: byId('pfAddress').value.trim(),
    city: byId('pfCity').value.trim(),
    pincode: byId('pfPincode').value.trim()
  };

  btn.disabled = true;
  showError(profileError, '');
  notice.hidden = true;
  try {
    const res = await updateCustomerApi(payload);
    setCustomerSession(getCustomerToken(), res.customer.name);
    fillProfile(res.customer);
    notice.textContent = 'Your details were saved.';
    notice.hidden = false;
  } catch (err) {
    if (err.status === 401) {
      clearCustomerSession();
      showAuth('Your session ended. Please sign in again.');
    } else {
      showError(profileError, err.message);
    }
  } finally {
    btn.disabled = false;
  }
});

/* ---------------- Google sign-in ---------------- */
let googleCredential = '';
const googleCompleteForm = byId('googleCompleteForm');

function showGoogleComplete(info) {
  byId('gName').value = info.name || '';
  byId('gEmail').textContent = info.email || '';
  document.querySelector('.auth-tabs').hidden = true;
  byId('googleBox').hidden = true;
  loginForm.hidden = true;
  registerForm.hidden = true;
  googleCompleteForm.hidden = false;
  showError(authError, '');
}

function cancelGoogleComplete() {
  googleCredential = '';
  googleCompleteForm.hidden = true;
  document.querySelector('.auth-tabs').hidden = false;
  byId('googleBox').hidden = false;
  setTab('login');
}

async function onGoogleCredential(response) {
  showError(authError, '');
  try {
    const res = await apiFetch('/api/customers/google', {
      method: 'POST',
      body: JSON.stringify({ credential: response.credential })
    });
    if (res.needsProfile) {
      googleCredential = response.credential;
      showGoogleComplete(res);
      return;
    }
    setCustomerSession(res.token, res.customer.name);
    afterAuth();
  } catch (err) {
    showError(authError, err.message);
  }
}

googleCompleteForm.addEventListener('submit', async (e) => {
  e.preventDefault();
  const btn = googleCompleteForm.querySelector('button[type="submit"]');
  const payload = {
    credential: googleCredential,
    phone: byId('gPhone').value.trim(),
    address: byId('gAddress').value.trim(),
    city: byId('gCity').value.trim(),
    pincode: byId('gPincode').value.trim()
  };

  const problems = [];
  const digits = payload.phone.replace(/\D/g, '').slice(-10);
  if (digits.length !== 10 || digits[0] < '6') problems.push('Enter a valid 10-digit mobile number.');
  if (payload.address.length < 5) problems.push('Enter your address.');
  if (payload.city.length < 2) problems.push('Enter your city or locality.');
  if (!/^[1-9][0-9]{5}$/.test(payload.pincode)) problems.push('Enter a valid 6-digit PIN code.');
  if (problems.length) { showError(authError, problems.join(' ')); return; }

  btn.disabled = true;
  showError(authError, '');
  try {
    const res = await apiFetch('/api/customers/google/complete', { method: 'POST', body: JSON.stringify(payload) });
    setCustomerSession(res.token, res.customer.name);
    afterAuth();
  } catch (err) {
    showError(authError, err.message);
  } finally {
    btn.disabled = false;
  }
});

byId('gCancel').addEventListener('click', (e) => { e.preventDefault(); cancelGoogleComplete(); });

// The button only appears when the server has a Google client id configured
async function initGoogle() {
  let clientId = '';
  try {
    const cfg = await apiFetch('/api/config');
    clientId = (cfg && cfg.googleClientId) || '';
  } catch {}
  if (!clientId) return;

  await new Promise((resolve) => {
    const script = document.createElement('script');
    script.src = 'https://accounts.google.com/gsi/client';
    script.async = true;
    script.onload = resolve;
    script.onerror = resolve;
    document.head.appendChild(script);
  });
  if (!window.google || !window.google.accounts || !window.google.accounts.id) return;

  window.google.accounts.id.initialize({ client_id: clientId, callback: onGoogleCredential });
  window.google.accounts.id.renderButton(byId('googleBtn'), {
    theme: 'outline',
    size: 'large',
    text: 'continue_with',
    width: 320
  });
  byId('googleBox').hidden = false;
}

/* ---------------- Start ---------------- */
if (params.get('tab') === 'register') setTab('register');
if (params.get('notice') === 'required') {
  authNotice.textContent = 'Please log in or create a free account to submit your repair request. Your form details are saved and will be waiting for you.';
  authNotice.hidden = false;
}

if (getCustomerToken()) {
  loadAccount().then((ok) => { if (ok && getNextPage()) afterAuth(); });
} else {
  showAuth();
  initGoogle();
}
