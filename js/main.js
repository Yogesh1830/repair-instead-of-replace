/* ==========================================================================
   Repair Instead of Replace - Shared UI Interactions
   ========================================================================== */

document.addEventListener('DOMContentLoaded', () => {
  initMobileNav();
  initFaqAccordion();
  initLoginMenu();
  initCustomerNav();
});

/**
 * Toggle mobile navigation menu on small screens.
 */
function initMobileNav() {
  const toggleBtn = document.getElementById('menuToggle');
  const navLinks = document.getElementById('navLinks');

  if (!toggleBtn || !navLinks) return;

  toggleBtn.addEventListener('click', () => {
    const isOpen = navLinks.classList.toggle('open');
    toggleBtn.setAttribute('aria-expanded', String(isOpen));
  });

  // Close mobile menu when a link is clicked
  navLinks.querySelectorAll('a').forEach((link) => {
    link.addEventListener('click', () => {
      navLinks.classList.remove('open');
      toggleBtn.setAttribute('aria-expanded', 'false');
    });
  });
}

/**
 * Expand/collapse FAQ items on the About page.
 */
function initFaqAccordion() {
  const faqItems = document.querySelectorAll('.faq-item');
  if (!faqItems.length) return;

  faqItems.forEach((item) => {
    const btn = item.querySelector('.faq-question');
    if (!btn) return;

    btn.setAttribute('aria-expanded', String(item.classList.contains('open')));

    btn.addEventListener('click', () => {
      const isCurrentlyOpen = item.classList.contains('open');
      faqItems.forEach((el) => {
        el.classList.remove('open');
        const elBtn = el.querySelector('.faq-question');
        if (elBtn) elBtn.setAttribute('aria-expanded', 'false');
      });
      if (!isCurrentlyOpen) {
        item.classList.add('open');
        btn.setAttribute('aria-expanded', 'true');
      }
    });
  });
}

/**
 * Show a temporary toast message in the bottom-right corner.
 */
function showToast(message) {
  let toast = document.getElementById('appToast');
  if (!toast) {
    toast = document.createElement('div');
    toast.id = 'appToast';
    toast.className = 'toast';
    toast.setAttribute('role', 'status');
    document.body.appendChild(toast);
  }

  toast.textContent = message;
  toast.classList.add('show');

  clearTimeout(window._toastTimer);
  window._toastTimer = setTimeout(() => {
    toast.classList.remove('show');
  }, 4500);
}

/**
 * Format an ISO date string into a readable short date.
 */
function formatShortDate(isoString) {
  const date = new Date(isoString);
  if (Number.isNaN(date.getTime())) return 'Recent';
  return date.toLocaleDateString('en-US', {
    month: 'short',
    day: 'numeric',
    year: 'numeric'
  });
}

/**
 * Escape HTML special characters before injecting user input into templates.
 */
function escapeHtml(text) {
  const div = document.createElement('div');
  div.textContent = text == null ? '' : String(text);
  return div.innerHTML;
}

/**
 * Login dropdown in the navbar (Admin Login / Technician Login).
 */
function initLoginMenu() {
  const btn = document.getElementById('loginMenuBtn');
  const menu = document.getElementById('loginMenu');
  if (!btn || !menu) return;

  const setOpen = (open) => {
    menu.classList.toggle('open', open);
    btn.setAttribute('aria-expanded', String(open));
  };

  btn.addEventListener('click', (e) => {
    e.stopPropagation();
    setOpen(!menu.classList.contains('open'));
  });
  document.addEventListener('click', (e) => {
    if (!menu.contains(e.target) && e.target !== btn) setOpen(false);
  });
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') setOpen(false);
  });
}
/**
 * When a customer is signed in, the Login dropdown shows "My Account" and a Sign out entry.
 * Reads the same localStorage keys that js/data.js writes, so it works on every page.
 */
function initCustomerNav() {
  let token = null;
  let name = '';
  try {
    token = localStorage.getItem('rir_customer_token');
    name = localStorage.getItem('rir_customer_name') || '';
  } catch {}
  if (!token) return;

  const link = document.querySelector('#loginMenu a[href="customer-login.html"]');
  const btn = document.getElementById('loginMenuBtn');
  const menu = document.getElementById('loginMenu');
  if (!link || !btn || !menu) return;

  link.textContent = 'My Account';
  const first = name.trim().split(/\s+/)[0] || '';
  if (first) btn.innerHTML = 'Hi, ' + escapeHtml(first.length > 12 ? first.slice(0, 12) + '…' : first) + ' &#9662;';

  const li = document.createElement('li');
  const out = document.createElement('a');
  out.href = '#';
  out.textContent = 'Sign out';
  out.addEventListener('click', (e) => {
    e.preventDefault();
    try {
      localStorage.removeItem('rir_customer_token');
      localStorage.removeItem('rir_customer_name');
    } catch {}
    window.location.href = 'index.html';
  });
  li.appendChild(out);
  link.parentElement.after(li);
}
