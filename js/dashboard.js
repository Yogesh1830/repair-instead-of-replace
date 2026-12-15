/* ==========================================================================
   Admin Dashboard Logic: Auth Session + Backend SQLite REST APIs
   ========================================================================== */

document.addEventListener('DOMContentLoaded', async () => {
  const tableBody = document.getElementById('requestsTableBody');
  const emptyState = document.getElementById('emptyState');
  const searchInput = document.getElementById('searchInput');
  const deviceFilter = document.getElementById('deviceFilter');
  const statusFilter = document.getElementById('statusFilter');
  const resetDemoBtn = document.getElementById('resetDemoBtn');

  const authStatusBanner = document.getElementById('authStatusBanner');
  const authStatusText = document.getElementById('authStatusText');
  const logoutBtn = document.getElementById('logoutBtn');
  const adminLoginCard = document.getElementById('adminLoginCard');
  const adminLoginForm = document.getElementById('adminLoginForm');
  const loginErrorText = document.getElementById('loginErrorText');
  const dashboardContent = document.getElementById('dashboardContent');

  const detailModal = document.getElementById('detailModal');
  const closeModalBtn = document.getElementById('closeModalBtn');
  const modalTicketId = document.getElementById('modalTicketId');
  const modalContent = document.getElementById('modalContent');

  if (!tableBody) return;

  let dashboardAbortController = null;
  let dashboardRequestSeq = 0;
  let isLoggingIn = false;
  let isResetting = false;
  const activeTicketActions = new Set();

  function getStatusClass(status) {
    if (status === 'Completed') return 'status-completed';
    if (status === 'In Progress') return 'status-in-progress';
    return 'status-pending';
  }

  function renderKpis(stats) {
    document.getElementById('kpiTotal').textContent = stats.total;
    document.getElementById('kpiPendingSub').textContent = `${stats.pendingCount} pending review`;
    document.getElementById('kpiCompleted').textContent = stats.completedCount;
    document.getElementById('kpiProgressSub').textContent = `${stats.inProgressCount} in progress`;
    document.getElementById('kpiMoneySaved').textContent = formatINR(stats.totalMoneySaved);
    document.getElementById('kpiCo2Saved').textContent = `${stats.totalCo2SavedKg} kg`;
    document.getElementById('kpiEwasteSub').textContent = `${Number(stats.totalEwasteKg).toFixed(2)} kg e-waste prevented`;
  }

  function renderRows(requests) {
    if (!requests || requests.length === 0) {
      tableBody.innerHTML = '';
      emptyState.style.display = 'block';
      return;
    }

    emptyState.style.display = 'none';
    tableBody.innerHTML = requests
      .map((req) => {
        const statusClass = getStatusClass(req.status);
        return `
          <tr>
            <td>
              <span class="ticket-id">${escapeHtml(req.id)}</span>
              <div style="font-size: 0.78rem; color: var(--text-muted); margin-top: 0.35rem;">
                ${formatShortDate(req.submittedAt)}
              </div>
              <div style="font-size: 0.78rem; color: var(--text-muted); margin-top: 0.2rem;">
                ${req.technicianName
                  ? `Technician: ${escapeHtml(req.technicianName)}${req.techAutoAssigned ? ' (auto)' : ''}`
                  : 'No technician assigned'}
              </div>
            </td>
            <td>
              <strong style="color: var(--text-dark);">${escapeHtml(req.customerName)}</strong>
              <div style="font-size: 0.82rem; color: var(--text-muted);">${escapeHtml(req.customerEmail)}</div>
              ${req.customerPhone ? `<div style="font-size: 0.82rem; color: var(--text-muted);">${escapeHtml(req.customerPhone)}</div>` : ''}
            </td>
            <td>
              <span class="device-badge">${escapeHtml(req.deviceType)}</span>
              <div style="font-weight: 600; margin-top: 0.35rem; color: var(--text-dark);">
                ${escapeHtml(req.deviceModel)}
              </div>
              <div style="font-size: 0.78rem; color: var(--green-700); font-weight: 600;">
                ${escapeHtml(req.urgency || 'Standard')}
              </div>
            </td>
            <td class="desc-cell">
              <strong style="display: block; font-size: 0.85rem; color: var(--green-800); margin-bottom: 0.2rem;">
                ${escapeHtml(req.issueLabel)}
              </strong>
              <span style="font-size: 0.87rem;">${escapeHtml(req.description)}</span>
            </td>
            <td>
              <strong style="color: var(--green-700);">${formatINR(req.estMin)}–${formatINR(req.estMax)}</strong>
              <div style="font-size: 0.8rem; color: var(--text-muted);">
                vs ${formatINR(req.replaceCost)} new
              </div>
              <div style="font-size: 0.78rem; color: var(--green-800);">
                -${req.co2SavedKg} kg CO2
              </div>
            </td>
            <td>
              <select
                class="status-select ${statusClass}"
                data-action="status"
                data-id="${escapeHtml(req.id)}"
                aria-label="Update status for ${escapeHtml(req.id)}"
              >
                <option value="Pending" ${req.status === 'Pending' ? 'selected' : ''}>Pending</option>
                <option value="In Progress" ${req.status === 'In Progress' ? 'selected' : ''}>In Progress</option>
                <option value="Completed" ${req.status === 'Completed' ? 'selected' : ''}>Completed</option>
              </select>
            </td>
            <td>
              <div style="display: flex; gap: 0.35rem; flex-wrap: wrap;">
                <button type="button" class="btn btn-outline btn-sm" data-action="view" data-id="${escapeHtml(req.id)}">
                  View
                </button>
                <button type="button" class="btn btn-danger-ghost" data-action="delete" data-id="${escapeHtml(req.id)}">
                  Delete
                </button>
              </div>
            </td>
          </tr>
        `;
      })
      .join('');
  }

  async function syncAuthStateAndLoad() {
    try {
      const session = await getAuthSessionApi();
      authStatusBanner.style.display = 'flex';

      resetDemoBtn.style.display = session.demoEnabled ? '' : 'none';

      if (session.authEnabled && !session.authenticated) {
        authStatusText.textContent = 'Admin authentication is active. Please sign in to manage repair tickets.';
        logoutBtn.style.display = 'none';
        adminLoginCard.style.display = 'block';
        dashboardContent.style.display = 'none';
        return;
      }

      adminLoginCard.style.display = 'none';
      dashboardContent.style.display = 'block';

      if (session.authEnabled) {
        authStatusText.textContent = 'Signed in as Admin (protected session active).';
        logoutBtn.style.display = 'inline-flex';
      } else {
        authStatusText.textContent =
          'Local Admin Mode: login is not enabled.';
        logoutBtn.style.display = 'none';
      }

      await renderDashboard();
    } catch (err) {
      authStatusBanner.style.display = 'none';
      adminLoginCard.style.display = 'none';
      dashboardContent.style.display = 'block';
      tableBody.innerHTML = `
        <tr>
          <td colspan="7" style="text-align: center; padding: 2rem; color: var(--red-700);">
            <strong>Unable to connect to backend:</strong> ${escapeHtml(err.message)}
          </td>
        </tr>
      `;
    }
  }

  async function renderDashboard() {
    const seq = ++dashboardRequestSeq;
    if (dashboardAbortController) {
      dashboardAbortController.abort();
    }
    dashboardAbortController = new AbortController();

    try {
      const data = await fetchDashboardData({
        search: searchInput.value.trim(),
        deviceType: deviceFilter.value,
        status: statusFilter.value,
        signal: dashboardAbortController.signal
      });
      if (seq !== dashboardRequestSeq) return;

      renderKpis(data.stats);
      renderRows(data.requests || []);
    } catch (err) {
      if (err && err.name === 'AbortError') return;
      if (err.status === 401) {
        clearAdminSession();
        await syncAuthStateAndLoad();
        return;
      }
      tableBody.innerHTML = `
        <tr>
          <td colspan="7" style="text-align: center; padding: 2rem; color: var(--red-700);">
            <strong>Unable to load repair requests:</strong> ${escapeHtml(err.message)}
          </td>
        </tr>
      `;
      emptyState.style.display = 'none';
    }
  }

  async function openDetailsModal(ticketId) {
    try {
      const ticket = await fetchRequestById(ticketId);
      const avgRepair = Math.round((Number(ticket.estMin) + Number(ticket.estMax)) / 2);
      const saved = Math.max(0, Number(ticket.replaceCost) - avgRepair);

      modalTicketId.textContent = ticket.id;
      modalContent.innerHTML = `
        <div class="mini-row">
          <div>
            <strong>${escapeHtml(ticket.customerName)}</strong>
            <span>${escapeHtml(ticket.customerEmail)}${ticket.customerPhone ? ' &middot; ' + escapeHtml(ticket.customerPhone) : ''}</span>
            ${ticket.customerAddress ? `<span>${escapeHtml(ticket.customerAddress)}</span>` : ''}
          </div>
          <span class="device-badge">${escapeHtml(ticket.deviceType)}</span>
        </div>

        <div>
          <strong style="color: var(--text-dark);">Device Model:</strong>
          <span>${escapeHtml(ticket.deviceModel)} (${escapeHtml(ticket.urgency || 'Standard')})</span>
        </div>

        <div>
          <strong style="color: var(--text-dark);">Issue Category:</strong>
          <span>${escapeHtml(ticket.issueLabel)}</span>
        </div>

        <div>
          <strong style="color: var(--text-dark);">Technician:</strong>
          <span>${ticket.technicianName
            ? `${escapeHtml(ticket.technicianName)} (${ticket.techAutoAssigned ? 'auto-assigned' : 'chosen by customer'})`
            : 'Not assigned'}</span>
        </div>

        <div style="background: var(--bg-page); border: 1px solid var(--border-light); border-radius: var(--radius-sm); padding: 0.9rem;">
          <strong style="display: block; color: var(--text-dark); margin-bottom: 0.35rem;">Problem Description</strong>
          <p style="color: var(--text-body);">${escapeHtml(ticket.description)}</p>
        </div>

        ${
          ticket.aiDiagnosisSummary
            ? `<div style="background: var(--green-50); border: 1px solid var(--border-green); border-radius: var(--radius-sm); padding: 0.9rem;">
                <strong style="display: block; color: var(--green-900); margin-bottom: 0.25rem;">Saved AI Diagnosis</strong>
                <p style="font-size: 0.88rem; color: var(--text-body);">${escapeHtml(ticket.aiDiagnosisSummary)}</p>
              </div>`
            : ''
        }

        <div class="eco-savings-grid" style="margin-bottom: 0;">
          <div class="eco-pill">
            <strong>${formatINR(ticket.estMin)} – ${formatINR(ticket.estMax)}</strong>
            <span>Est. Repair (Saves ~${formatINR(saved)})</span>
          </div>
          <div class="eco-pill">
            <strong>${ticket.co2SavedKg} kg CO2</strong>
            <span>${ticket.eWasteKg} kg e-waste avoided</span>
          </div>
        </div>
      `;

      detailModal.classList.add('open');
    } catch (err) {
      showToast(err.message);
    }
  }

  // Admin Login Form
  if (adminLoginForm) {
    const loginSubmitBtn = adminLoginForm.querySelector('button[type="submit"]');
    adminLoginForm.addEventListener('submit', async (e) => {
      e.preventDefault();
      if (isLoggingIn) return;
      isLoggingIn = true;
      loginErrorText.style.display = 'none';
      const username = document.getElementById('adminUsername').value.trim();
      const password = document.getElementById('adminPassword').value;

      if (loginSubmitBtn) {
        loginSubmitBtn.disabled = true;
        loginSubmitBtn.textContent = 'Signing In...';
      }

      try {
        await adminLoginApi(username, password);
        document.getElementById('adminPassword').value = '';
        showToast('Signed in to Admin Dashboard.');
        await syncAuthStateAndLoad();
      } catch (err) {
        loginErrorText.textContent = err.message;
        loginErrorText.style.display = 'block';
      } finally {
        isLoggingIn = false;
        if (loginSubmitBtn) {
          loginSubmitBtn.disabled = false;
          loginSubmitBtn.textContent = 'Sign In to Dashboard';
        }
      }
    });
  }

  if (logoutBtn) {
    logoutBtn.addEventListener('click', async () => {
      clearAdminSession();
      showToast('Signed out.');
      await syncAuthStateAndLoad();
    });
  }

  // Event delegation for status changes, View modal, and Delete button
  tableBody.addEventListener('change', async (e) => {
    const target = e.target;
    if (target.matches('select[data-action="status"]')) {
      const id = target.getAttribute('data-id');
      if (activeTicketActions.has(id)) return;
      activeTicketActions.add(id);
      target.disabled = true;
      try {
        await updateRequestStatusApi(id, target.value);
        showToast(`Updated ${id} to "${target.value}"`);
      } catch (err) {
        showToast(err.message);
      } finally {
        activeTicketActions.delete(id);
        target.disabled = false;
        await renderDashboard();
      }
    }
  });

  tableBody.addEventListener('click', async (e) => {
    const btn = e.target.closest('button[data-action]');
    if (!btn || btn.disabled) return;

    const action = btn.getAttribute('data-action');
    const id = btn.getAttribute('data-id');
    if (activeTicketActions.has(`${action}:${id}`)) return;
    activeTicketActions.add(`${action}:${id}`);

    const originalText = btn.textContent;
    btn.disabled = true;
    btn.textContent = action === 'delete' ? 'Deleting...' : 'Loading...';

    try {
      if (action === 'view') {
        await openDetailsModal(id);
      } else if (action === 'delete') {
        await deleteRepairRequestApi(id);
        showToast(`Removed request ${id}`);
        await renderDashboard();
      }
    } catch (err) {
      showToast(err.message);
    } finally {
      activeTicketActions.delete(`${action}:${id}`);
      if (btn.isConnected) {
        btn.disabled = false;
        btn.textContent = originalText;
      }
    }
  });

  let searchDebounce;
  searchInput.addEventListener('input', () => {
    clearTimeout(searchDebounce);
    searchDebounce = setTimeout(renderDashboard, 250);
  });
  deviceFilter.addEventListener('change', renderDashboard);
  statusFilter.addEventListener('change', renderDashboard);

  resetDemoBtn.addEventListener('click', async () => {
    if (isResetting) return;
    isResetting = true;
    const originalText = resetDemoBtn.textContent;
    resetDemoBtn.disabled = true;
    resetDemoBtn.textContent = 'Resetting...';
    try {
      await resetDemoRequestsApi();
      searchInput.value = '';
      deviceFilter.value = 'All';
      statusFilter.value = 'All';
      await renderDashboard();
      showToast('Demo repair requests restored in database.');
    } catch (err) {
      showToast(err.message);
    } finally {
      isResetting = false;
      resetDemoBtn.disabled = false;
      resetDemoBtn.textContent = originalText;
    }
  });

  closeModalBtn.addEventListener('click', () => {
    detailModal.classList.remove('open');
  });

  detailModal.addEventListener('click', (e) => {
    if (e.target === detailModal) {
      detailModal.classList.remove('open');
    }
  });

  await syncAuthStateAndLoad();
});
