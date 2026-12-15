/* ==========================================================================
   Repair Instead of Replace - API Client & INR Formatting Utilities
   Connects the frontend to the ASP.NET Core + SQLite backend API.
   ========================================================================== */

// When served by the backend (http://localhost:5000 or HTTPS production), use same-origin relative URLs.
// When opened from file:// or a local static dev server (Live Server, etc.), point to the local backend server.
const API_BASE = (() => {
  if (window.location.protocol === 'file:') {
    return 'http://localhost:5000';
  }
  const host = window.location.hostname;
  const isLocalHost = host === 'localhost' || host === '127.0.0.1';
  if (window.location.protocol === 'http:' && isLocalHost && window.location.port !== '5000') {
    return `http://${host}:5000`;
  }
  return '';
})();

const ADMIN_KEY_SESSION = 'rir_admin_api_key';
const ADMIN_TOKEN_SESSION = 'rir_admin_token';

// Indian Rupee formatter using en-IN locale (e.g., ₹1,25,000)
const inrFormatter = new Intl.NumberFormat('en-IN', {
  style: 'currency',
  currency: 'INR',
  maximumFractionDigits: 0
});

function formatINR(amount) {
  return inrFormatter.format(Number(amount) || 0);
}

// Populated from GET /api/catalog on page load
let DEVICE_CATALOG = {};

function getAdminHeaders() {
  const headers = {};
  const token = sessionStorage.getItem(ADMIN_TOKEN_SESSION);
  const key = sessionStorage.getItem(ADMIN_KEY_SESSION);
  if (token) headers['Authorization'] = `Bearer ${token}`;
  if (key) headers['X-Admin-Key'] = key;
  return headers;
}

function clearAdminSession() {
  sessionStorage.removeItem(ADMIN_TOKEN_SESSION);
  sessionStorage.removeItem(ADMIN_KEY_SESSION);
}

/**
 * Perform a fetch request and parse JSON safely with helpful errors.
 */
async function apiFetch(path, options = {}) {
  let response;
  try {
    response = await fetch(`${API_BASE}${path}`, {
      ...options,
      headers: {
        'Content-Type': 'application/json',
        ...(options.headers || {})
      }
    });
  } catch (networkErr) {
    if (networkErr && networkErr.name === 'AbortError') {
      throw networkErr;
    }
    throw new Error(
      'Cannot reach the server. Please try again in a minute.'
    );
  }

  const text = await response.text();
  let data = null;
  try {
    data = text ? JSON.parse(text) : null;
  } catch {
    data = null;
  }

  if (!response.ok) {
    const retryAfterHeader = response.headers.get('Retry-After');
    const retrySeconds = retryAfterHeader ? Number.parseInt(retryAfterHeader, 10) : NaN;
    const rateLimitHint = Number.isFinite(retrySeconds) && retrySeconds > 0
      ? `Too many requests. Please wait ${retrySeconds} seconds and try again.`
      : 'Too many requests. Please wait a moment and try again.';

    const fallbackMessages = {
      400: 'Invalid input provided. Please check your form fields and try again.',
      401: 'Admin authentication required. Please sign in and try again.',
      403: 'Access denied. You do not have permission for this action.',
      404: 'The service or record was not found. Please try again later.',
      405: 'This action is not supported on the current server.',
      429: rateLimitHint,
      500: 'Server error while processing your request. Please try again.',
      502: 'AI diagnosis service could not complete the request. Please try again.',
      503: 'Service is temporarily unavailable. Please try again shortly.',
      504: 'The server took too long to respond. Please try again.'
    };
    const parsedMessage =
      (data && (data.error || data.detail || data.title)) ||
      fallbackMessages[response.status] ||
      `Server returned an unexpected error (HTTP ${response.status}).`;
    const err = new Error(parsedMessage);
    err.status = response.status;
    err.data = data;
    throw err;
  }

  return data;
}

async function loadCatalog() {
  const catalog = await apiFetch('/api/catalog');
  DEVICE_CATALOG = catalog || {};
  return DEVICE_CATALOG;
}

async function fetchEstimate(deviceType, issueKey, urgency, signal) {
  const params = new URLSearchParams({ deviceType, issueKey, urgency });
  return apiFetch(`/api/estimate?${params.toString()}`, { signal });
}

async function diagnoseWithAiApi(payload) {
  return apiFetch('/api/ai/diagnose', {
    method: 'POST',
    body: JSON.stringify(payload)
  });
}

async function getAuthSessionApi() {
  return apiFetch('/api/auth/session', {
    headers: getAdminHeaders()
  });
}

async function adminLoginApi(username, password) {
  const result = await apiFetch('/api/auth/login', {
    method: 'POST',
    body: JSON.stringify({ username, password })
  });
  if (result && result.token) {
    sessionStorage.setItem(ADMIN_TOKEN_SESSION, result.token);
  }
  return result;
}

async function fetchDashboardData({ search = '', deviceType = 'All', status = 'All', signal } = {}) {
  const params = new URLSearchParams({ search, deviceType, status });
  return apiFetch(`/api/requests?${params.toString()}`, {
    headers: getAdminHeaders(),
    signal
  });
}

async function fetchRequestById(ticketId) {
  return apiFetch(`/api/requests/${encodeURIComponent(ticketId)}`, {
    headers: getAdminHeaders()
  });
}

async function createRepairRequestApi(payload) {
  return apiFetch('/api/requests', {
    method: 'POST',
    headers: getCustomerHeaders(),
    body: JSON.stringify(payload)
  });
}

async function updateRequestStatusApi(ticketId, status) {
  return apiFetch(`/api/requests/${encodeURIComponent(ticketId)}/status`, {
    method: 'PATCH',
    headers: getAdminHeaders(),
    body: JSON.stringify({ status })
  });
}

async function deleteRepairRequestApi(ticketId) {
  return apiFetch(`/api/requests/${encodeURIComponent(ticketId)}`, {
    method: 'DELETE',
    headers: getAdminHeaders()
  });
}

async function resetDemoRequestsApi() {
  return apiFetch('/api/requests/reset', {
    method: 'POST',
    headers: getAdminHeaders()
  });
}

/* ---------------- Technicians ---------------- */
const TECH_TOKEN_SESSION = 'rir_tech_token';

function getTechToken() {
  try { return sessionStorage.getItem(TECH_TOKEN_SESSION); } catch { return null; }
}
function setTechToken(token) {
  try { sessionStorage.setItem(TECH_TOKEN_SESSION, token); } catch {}
}
function clearTechToken() {
  try { sessionStorage.removeItem(TECH_TOKEN_SESSION); } catch {}
}
function getTechHeaders() {
  const token = getTechToken();
  return token ? { Authorization: `Bearer ${token}` } : {};
}

async function fetchTechniciansApi(deviceType) {
  const query = deviceType ? `?deviceType=${encodeURIComponent(deviceType)}` : '';
  return apiFetch(`/api/technicians${query}`);
}

async function registerTechnicianApi(payload) {
  return apiFetch('/api/technicians/register', { method: 'POST', body: JSON.stringify(payload) });
}

async function technicianLoginApi(phone, password) {
  return apiFetch('/api/technicians/login', { method: 'POST', body: JSON.stringify({ phone, password }) });
}

async function fetchTechnicianMeApi() {
  return apiFetch('/api/technician/me', { headers: getTechHeaders() });
}

async function markTechnicianJobsSeenApi() {
  return apiFetch('/api/technician/jobs/seen', { method: 'POST', headers: getTechHeaders() });
}

async function deleteTechnicianAccountApi() {
  return apiFetch('/api/technician/me', { method: 'DELETE', headers: getTechHeaders() });
}

/* ---------------- Customers ---------------- */
// Kept in localStorage (not sessionStorage) so customers stay signed in between visits for 7 days.
const CUSTOMER_TOKEN_KEY = 'rir_customer_token';
const CUSTOMER_NAME_KEY = 'rir_customer_name';

function getCustomerToken() {
  try { return localStorage.getItem(CUSTOMER_TOKEN_KEY); } catch { return null; }
}
function getCustomerName() {
  try { return localStorage.getItem(CUSTOMER_NAME_KEY) || ''; } catch { return ''; }
}
function setCustomerSession(token, name) {
  try {
    localStorage.setItem(CUSTOMER_TOKEN_KEY, token);
    localStorage.setItem(CUSTOMER_NAME_KEY, name || '');
  } catch {}
}
function clearCustomerSession() {
  try {
    localStorage.removeItem(CUSTOMER_TOKEN_KEY);
    localStorage.removeItem(CUSTOMER_NAME_KEY);
  } catch {}
}
function getCustomerHeaders() {
  const token = getCustomerToken();
  return token ? { Authorization: `Bearer ${token}` } : {};
}

async function customerRegisterApi(payload) {
  return apiFetch('/api/customers/register', { method: 'POST', body: JSON.stringify(payload) });
}

async function customerLoginApi(identifier, password) {
  return apiFetch('/api/customers/login', { method: 'POST', body: JSON.stringify({ identifier, password }) });
}

async function fetchCustomerMeApi() {
  return apiFetch('/api/customer/me', { headers: getCustomerHeaders() });
}

async function updateCustomerApi(payload) {
  return apiFetch('/api/customer/me', { method: 'PUT', headers: getCustomerHeaders(), body: JSON.stringify(payload) });
}
