/* Shared helpers for the browser-only technician demo (registration + login).
   Data lives in this browser only. It is a prototype, not real security. */
const TECH_KEY = 'rir_demo_technician_profiles';
const TECH_SESSION = 'rir_tech_session';

function techProfiles() {
  try { return JSON.parse(localStorage.getItem(TECH_KEY) || '[]'); } catch { return []; }
}
function saveTechProfiles(list) { localStorage.setItem(TECH_KEY, JSON.stringify(list)); }
function normPhone(v) { return String(v || '').replace(/\D/g, '').slice(-10); }
function randomSalt() {
  const a = new Uint8Array(16);
  crypto.getRandomValues(a);
  return Array.from(a, b => b.toString(16).padStart(2, '0')).join('');
}
async function hashPassword(salt, password) {
  const buf = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(salt + ':' + password));
  return Array.from(new Uint8Array(buf), b => b.toString(16).padStart(2, '0')).join('');
}
function getTechSession() { try { return sessionStorage.getItem(TECH_SESSION); } catch { return null; } }
function setTechSession(phone) { try { sessionStorage.setItem(TECH_SESSION, phone); } catch {} }
function clearTechSession() { try { sessionStorage.removeItem(TECH_SESSION); } catch {} }