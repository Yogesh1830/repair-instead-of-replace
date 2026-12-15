/* ==========================================================================
   Repair Page Logic: Connected to Backend Estimation, AI & Submission APIs
   ========================================================================== */

document.addEventListener('DOMContentLoaded', async () => {
  const form = document.getElementById('repairForm');
  const issueSelect = document.getElementById('issueSelect');
  const urgencySelect = document.getElementById('urgencySelect');
  const deviceRadios = document.querySelectorAll('input[name="deviceType"]');
  const successAlert = document.getElementById('submitSuccessAlert');
  const successText = document.getElementById('submitSuccessText');
  const submitAnotherBtn = document.getElementById('submitAnotherBtn');
  const submitBtn = form ? form.querySelector('button[type="submit"]') : null;
  const aiDiagnoseBtn = document.getElementById('aiDiagnoseBtn');
  const aiDiagnosisCard = document.getElementById('aiDiagnosisCard');
  const technicianSelect = document.getElementById('technicianSelect');
  const technicianHint = document.getElementById('technicianHint');
  const accountBox = document.getElementById('accountBox');

  if (!form) return;

  let estimateRequestSeq = 0;
  let estimateAbortController = null;
  const estimateCache = new Map();
  const aiDiagnosisCache = new Map();
  let isDiagnosing = false;
  let isSubmitting = false;
  let lastAiDiagnosisSummary = null;
  let currentCustomer = null;

  const DRAFT_KEY = 'rir_repair_draft';
  const LOGIN_URL = 'customer-login.html?next=repair.html';

  // Load device catalog from backend SQLite database
  try {
    await loadCatalog();
  } catch (err) {
    showToast(err.message);
  }

  // ----- Login gate: AI Diagnosis + estimates are free, submitting a request needs an account -----
  function saveDraft() {
    try {
      sessionStorage.setItem(DRAFT_KEY, JSON.stringify({
        deviceType: getSelectedDevice(),
        deviceModel: document.getElementById('deviceModel').value,
        issueKey: issueSelect.value,
        urgency: urgencySelect.value,
        description: document.getElementById('problemDescription').value,
        technicianId: technicianSelect ? technicianSelect.value : 'auto'
      }));
    } catch {}
  }

  function readDraft() {
    try {
      const raw = sessionStorage.getItem(DRAFT_KEY);
      sessionStorage.removeItem(DRAFT_KEY);
      return raw ? JSON.parse(raw) : null;
    } catch {
      return null;
    }
  }

  function updateSubmitLabel() {
    if (submitBtn) submitBtn.textContent = currentCustomer ? 'Submit Repair Request' : 'Log in to Submit Request';
  }

  function renderAccountBox() {
    if (!accountBox) return;
    if (currentCustomer) {
      const c = currentCustomer;
      accountBox.innerHTML = `
        <div class="account-strip">
          <strong>${escapeHtml(c.name)}</strong>
          <div class="acct-line">
            <span>${escapeHtml(c.email)}</span>
            <span>+91 ${escapeHtml(c.phone)}</span>
            <span>${escapeHtml(c.address)}, ${escapeHtml(c.city)} - ${escapeHtml(c.pincode)}</span>
          </div>
          <div class="acct-links"><a href="customer-login.html">Edit my details</a></div>
        </div>`;
    } else {
      accountBox.innerHTML = `
        <div class="login-gate">
          <strong>Login required to submit a request</strong>
          <p>Cost estimates and AI Diagnosis are free to use. To send your request to a technician, please log in or create a free account. What you have filled in below will be kept.</p>
          <div class="gate-actions">
            <a class="btn btn-primary btn-sm" href="${LOGIN_URL}" data-gate>Log in</a>
            <a class="btn btn-secondary btn-sm" href="${LOGIN_URL}&tab=register" data-gate>Create account</a>
          </div>
        </div>`;
      accountBox.querySelectorAll('[data-gate]').forEach((a) => a.addEventListener('click', saveDraft));
    }
    updateSubmitLabel();
  }

  async function loadCustomer() {
    currentCustomer = null;
    if (getCustomerToken()) {
      try {
        const data = await fetchCustomerMeApi();
        currentCustomer = data.customer;
      } catch (err) {
        if (err.status === 401) clearCustomerSession();
      }
    }
    renderAccountBox();
  }

  await loadCustomer();

  // Pre-select device if ?device=Laptop etc. is passed in the URL
  const params = new URLSearchParams(window.location.search);
  const preselectedDevice = params.get('device');
  if (preselectedDevice) {
    const matchingRadio = Array.from(deviceRadios).find((radio) => radio.value === preselectedDevice);
    if (matchingRadio) {
      matchingRadio.checked = true;
    }
  }

  function getSelectedDevice() {
    const checked = document.querySelector('input[name="deviceType"]:checked');
    return checked ? checked.value : 'Mobile';
  }

  // Fill the technician dropdown with registered technicians who can handle the chosen device
  let technicianLoadSeq = 0;
  async function loadTechnicians() {
    if (!technicianSelect) return;
    const seq = ++technicianLoadSeq;
    const previous = technicianSelect.value;

    let list = [];
    try {
      list = await fetchTechniciansApi(); // everyone in the public directory, whatever the device
    } catch {
      list = [];
    }
    if (seq !== technicianLoadSeq) return;

    technicianSelect.innerHTML = '';
    const autoOption = document.createElement('option');
    autoOption.value = 'auto';
    autoOption.textContent = 'Best available technician (we pick for you)';
    technicianSelect.appendChild(autoOption);

    // Specialists for the chosen device first, then everyone else in the directory
    const device = getSelectedDevice();
    const fits = (t) => {
      const service = (t.services || [])[0];
      if (device === 'Mobile') return service === 'Mobile';
      if (device === 'Laptop') return service === 'Laptop';
      if (device === 'Tablet') return service === 'Mobile' || service === 'Laptop';
      return true;
    };
    list.sort((a, b) => Number(fits(b)) - Number(fits(a)));
    list.forEach((t) => {
      const opt = document.createElement('option');
      opt.value = t.id;
      opt.textContent = `${t.name} - ${t.area} (${(t.services || []).join(', ')})`;
      technicianSelect.appendChild(opt);
    });

    if (list.some((t) => t.id === previous)) technicianSelect.value = previous;

    if (technicianHint) {
      technicianHint.textContent = list.length
        ? 'Every technician from the public directory is listed (specialists for your device first). Pick one, or leave this on "Best available" and we will choose the one with the lightest workload. Your name, phone, address and problem details are shared with the technician.'
        : 'No technician is registered yet. Your request will still be saved and our team will assign one.';
    }
  }

  function syncIssueLabels(deviceType) {
    const profile = DEVICE_CATALOG[deviceType];
    if (!profile || !profile.issues) return;

    Array.from(issueSelect.options).forEach((opt) => {
      const issueInfo = profile.issues[opt.value];
      if (issueInfo) {
        opt.textContent = issueInfo.label;
      }
    });
  }

  async function updateEstimatorAndComparison() {
    const deviceType = getSelectedDevice();
    const issueKey = issueSelect.value;
    const urgency = urgencySelect.value;

    syncIssueLabels(deviceType);

    const currentSeq = ++estimateRequestSeq;
    const estCacheKey = `${deviceType}|${issueKey}|${urgency}`;

    try {
      let est = estimateCache.get(estCacheKey);
      if (!est) {
        if (estimateAbortController) {
          estimateAbortController.abort();
        }
        estimateAbortController = new AbortController();
        est = await fetchEstimate(deviceType, issueKey, urgency, estimateAbortController.signal);
        estimateCache.set(estCacheKey, est);
      }
      if (currentSeq !== estimateRequestSeq) return;

      document.getElementById('estDeviceBadge').textContent = est.deviceLabel;
      document.getElementById('estRange').textContent = `${formatINR(est.min)} – ${formatINR(est.max)}`;
      document.getElementById('estIssueName').textContent = est.issueLabel;
      document.getElementById('estMoneySaved').textContent = formatINR(est.moneySaved);
      document.getElementById('estCo2Saved').textContent = `${est.co2SavedKg} kg`;
      document.getElementById('estReplaceCost').textContent = formatINR(est.replaceCost);
      document.getElementById('estEwaste').textContent = `${est.eWasteKg} kg`;
      document.getElementById('estTurnaround').textContent = est.turnaround;
      document.getElementById('estUrgency').textContent = est.urgency;

      document.getElementById('cmpDeviceHeading').textContent = est.deviceLabel;
      document.getElementById('cmpRepairPrice').textContent = `${formatINR(est.min)} – ${formatINR(est.max)}`;
      document.getElementById('cmpReplacePrice').textContent = formatINR(est.replaceCost);
      document.getElementById('cmpReplaceCo2').textContent = `${est.co2SavedKg} kg CO2e (Manufacturing)`;
      document.getElementById('cmpReplaceEwaste').textContent = `${est.eWasteKg} kg discarded hardware`;

      const repairRatio = Math.min(90, Math.max(8, Math.round((est.avgRepair / est.replaceCost) * 100)));
      const replaceRatio = 100 - repairRatio;
      document.getElementById('barRepairCost').style.width = `${repairRatio}%`;
      document.getElementById('barReplaceCost').style.width = `${replaceRatio}%`;
      document.getElementById('barCostLabel').textContent = `${repairRatio}% of replacement price`;

      document.getElementById('verdictText').textContent =
        `Repairing your ${est.deviceLabel} saves around ${formatINR(est.moneySaved)} (${est.savingsPercent}%) and prevents ${est.co2SavedKg} kg of CO2 emissions.`;
    } catch (err) {
      if (err && err.name === 'AbortError') return;
      if (currentSeq === estimateRequestSeq) {
        showToast(err.message);
      }
    }
  }

  deviceRadios.forEach((radio) => radio.addEventListener('change', updateEstimatorAndComparison));
  issueSelect.addEventListener('change', updateEstimatorAndComparison);
  urgencySelect.addEventListener('change', updateEstimatorAndComparison);
  deviceRadios.forEach((radio) => radio.addEventListener('change', loadTechnicians));

  // Bring back what the visitor typed before they were sent to log in
  const draft = readDraft();
  if (draft) {
    const radio = Array.from(deviceRadios).find((r) => r.value === draft.deviceType);
    if (radio) radio.checked = true;
    document.getElementById('deviceModel').value = draft.deviceModel || '';
    document.getElementById('problemDescription').value = draft.description || '';
    if (draft.issueKey) issueSelect.value = draft.issueKey;
    if (draft.urgency) urgencySelect.value = draft.urgency;
    await loadTechnicians();
    if (technicianSelect && draft.technicianId &&
        Array.from(technicianSelect.options).some((o) => o.value === draft.technicianId)) {
      technicianSelect.value = draft.technicianId;
    }
  }

  // Real AI Diagnosis via POST /api/ai/diagnose (Google Gemini)
  if (aiDiagnoseBtn && aiDiagnosisCard) {
    function renderAiDiagnosis(d) {
      lastAiDiagnosisSummary =
        `[${d.provider} (${d.model}) | Repairability: ${d.repairabilityScore}/10] ` +
        `Cause: ${d.likelyCause} Fix: ${d.recommendedFix}`;

      aiDiagnosisCard.className = 'ai-card show';
      aiDiagnosisCard.innerHTML = `
        <div style="display: flex; align-items: center; justify-content: space-between; gap: 0.75rem; flex-wrap: wrap;">
          <strong style="color: var(--green-900);">AI Diagnostic Insight (${escapeHtml(d.provider)})</strong>
          <span class="badge-eco">Repairability: ${escapeHtml(d.repairabilityScore)}/10</span>
        </div>
        <div class="ai-grid">
          <div><strong>Likely Cause:</strong> ${escapeHtml(d.likelyCause)}</div>
          <div><strong>Recommended Fix:</strong> ${escapeHtml(d.recommendedFix)}</div>
          <div><strong>Repair vs Replace Advice:</strong> ${escapeHtml(d.repairVsReplaceAdvice)}</div>
          <div><strong>Safety Tip:</strong> ${escapeHtml(d.safetyTip)}</div>
        </div>
      `;
    }

    aiDiagnoseBtn.addEventListener('click', async () => {
      if (isDiagnosing) return;

      const deviceType = getSelectedDevice();
      const deviceModel = document.getElementById('deviceModel').value.trim();
      const issueKey = issueSelect.value;
      const urgency = urgencySelect.value;
      const description = document.getElementById('problemDescription').value.trim();

      if (!deviceModel || description.length < 5) {
        showToast('Enter your Brand & Model and a Problem Description (min 5 chars) for AI diagnosis.');
        return;
      }

      const diagKey = `${deviceType}|${deviceModel.toLowerCase()}|${issueKey}|${urgency}|${description}`;
      if (aiDiagnosisCache.has(diagKey)) {
        renderAiDiagnosis(aiDiagnosisCache.get(diagKey));
        return;
      }

      isDiagnosing = true;
      aiDiagnoseBtn.disabled = true;
      aiDiagnoseBtn.textContent = 'Analyzing with AI...';

      try {
        const res = await diagnoseWithAiApi({
          deviceType,
          deviceModel,
          issueKey,
          description,
          urgency
        });

        aiDiagnosisCache.set(diagKey, res.diagnosis);
        renderAiDiagnosis(res.diagnosis);
      } catch (err) {
        lastAiDiagnosisSummary = null;
        aiDiagnosisCard.className = 'ai-card warning show';
        aiDiagnosisCard.innerHTML = `
          <strong>AI Diagnosis Unavailable</strong>
          <p style="margin-top: 0.35rem; font-size: 0.9rem;">${escapeHtml(err.message)}</p>
        `;
      } finally {
        isDiagnosing = false;
        aiDiagnoseBtn.disabled = false;
        aiDiagnoseBtn.textContent = 'AI Diagnosis';
      }
    });
  }

  // Handle form submission via POST /api/requests
  form.addEventListener('submit', async (e) => {
    e.preventDefault();
    if (isSubmitting) return;

    // Not signed in: keep the form and send them to log in first
    if (!currentCustomer) {
      saveDraft();
      window.location.href = `${LOGIN_URL}&notice=required`;
      return;
    }
    isSubmitting = true;

    const requestPayload = {
      deviceType: getSelectedDevice(),
      deviceModel: document.getElementById('deviceModel').value.trim(),
      issueKey: issueSelect.value,
      description: document.getElementById('problemDescription').value.trim(),
      urgency: urgencySelect.value,
      aiDiagnosisSummary: lastAiDiagnosisSummary,
      technicianId: technicianSelect ? technicianSelect.value : 'auto'
    };

    if (submitBtn) {
      submitBtn.disabled = true;
      submitBtn.textContent = 'Submitting Request...';
    }

    try {
      const result = await createRepairRequestApi(requestPayload);
      const createdTicket = result.ticket;
      const emailInfo = result.emailNotification;

      let confirmationMsg =
        `Ticket ${createdTicket.id} for your ${createdTicket.deviceType} (${createdTicket.deviceModel}) has been saved with an estimated repair cost of ${formatINR(createdTicket.estMin)}–${formatINR(createdTicket.estMax)}. You can follow it any time under Login > My Account.`;

      if (emailInfo && emailInfo.sent) {
        confirmationMsg += ` ${emailInfo.message}`;
      }

      const tech = result.technician;
      confirmationMsg += tech
        ? ` ${tech.autoAssigned ? 'We picked' : 'You chose'} ${tech.name} (${tech.area}) for this repair, and they have been notified about your problem.`
        : ' No technician is registered for this device type yet, so our team will assign one and contact you.';

      successText.textContent = confirmationMsg;
      successAlert.classList.add('show');
      showToast(`Submitted request ${createdTicket.id}!`);

      form.reset();
      lastAiDiagnosisSummary = null;
      if (aiDiagnosisCard) {
        aiDiagnosisCard.className = 'ai-card';
        aiDiagnosisCard.innerHTML = '';
      }
      document.querySelector('input[name="deviceType"][value="Mobile"]').checked = true;
      loadTechnicians();
      await updateEstimatorAndComparison();
      window.scrollTo({ top: 0, behavior: 'smooth' });
    } catch (err) {
      if (err.status === 401) {
        // Session expired while the form was open: keep the form and ask them to log in again
        clearCustomerSession();
        saveDraft();
        window.location.href = `${LOGIN_URL}&notice=required`;
        return;
      }
      showToast(err.message);
    } finally {
      isSubmitting = false;
      if (submitBtn) {
        submitBtn.disabled = false;
        updateSubmitLabel();
      }
    }
  });

  if (submitAnotherBtn) {
    submitAnotherBtn.addEventListener('click', () => {
      successAlert.classList.remove('show');
      document.getElementById('deviceModel').focus();
    });
  }

  loadTechnicians();
  await updateEstimatorAndComparison();
});
