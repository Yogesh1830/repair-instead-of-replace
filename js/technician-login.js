/* Technician login (browser-only demo). Pairs with js/tech-store.js */
const $ = id => document.getElementById(id);
const loginCard = $('loginCard'), accountCard = $('accountCard'), errorBox = $('loginError');

function showLogin(message) {
  accountCard.hidden = true;
  loginCard.hidden = false;
  errorBox.textContent = message || '';
  errorBox.style.display = message ? 'block' : 'none';
}
function showAccount(p) {
  loginCard.hidden = true;
  accountCard.hidden = false;
  $('acctName').textContent = p.name;
  $('acctPhone').textContent = p.phone;
  $('acctArea').textContent = p.area;
  $('acctService').textContent = (p.services || []).join(', ');
  $('acctAddress').textContent = p.address || 'Not provided';
  $('acctDetails').textContent = p.details || 'Not provided';
}
function currentProfile() {
  const s = getTechSession();
  return s ? techProfiles().find(p => normPhone(p.phone) === s) : null;
}

$('techLoginForm').addEventListener('submit', async e => {
  e.preventDefault();
  const phone = normPhone($('loginPhone').value);
  const password = $('loginPassword').value;
  if (!window.crypto || !crypto.subtle) { showLogin('This browser cannot sign in here. Open the site over https.'); return; }
  const profile = techProfiles().find(p => normPhone(p.phone) === phone);
  const ok = profile && profile.hash && profile.salt && (await hashPassword(profile.salt, password)) === profile.hash;
  if (!ok) { showLogin('Phone number or password is incorrect.'); return; }
  setTechSession(phone);
  $('loginPassword').value = '';
  showAccount(profile);
});

$('logoutBtn').addEventListener('click', () => { clearTechSession(); showLogin(); });

$('removeListingBtn').addEventListener('click', () => {
  const p = currentProfile();
  if (!p) { showLogin(); return; }
  if (!confirm('Remove your listing from the directory? This cannot be undone.')) return;
  saveTechProfiles(techProfiles().filter(x => normPhone(x.phone) !== normPhone(p.phone)));
  clearTechSession();
  showLogin('Your listing was removed.');
});

const existing = currentProfile();
existing ? showAccount(existing) : showLogin();