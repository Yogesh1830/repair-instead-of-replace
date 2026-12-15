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

  if (!form) return;

  let estimateRequestSeq = 0;
  let estimateAbortController = null;
  const estimateCache = new Map();
  const aiDiagnosisCache = new Map();
  let isDiagnosing = false;
  let isSubmitting = false;
  let lastAiDiagnosisSummary = null;

  // Load device catalog from backend SQLite database
  try {
    await loadCatalog();
  } catch (err) {
    showToast(err.message);
  }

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
      list = await fetchTechniciansApi(getSelectedDevice());
    } catch {
      list = [];
    }
    if (seq !== technicianLoadSeq) return;

    technicianSelect.innerHTML = '';
    const autoOption = document.createElement('option');
    autoOption.value = 'auto';
    autoOption.textContent = 'Best available technician (we pick for you)';
    technicianSelect.appendChild(autoOption);

    list.forEach((t) => {
      const opt = document.createElement('option');
      opt.value = t.id;
      opt.textContent = `${t.name} - ${t.area} (${(t.services || []).join(', ')})`;
      technicianSelect.appendChild(opt);
    });

    if (list.some((t) => t.id === previous)) technicianSelect.value = previous;

    if (technicianHint) {
      technicianHint.textContent = list.length
        ? 'Pick your favourite technician, or leave this on "Best available" and we will choose the one with the lightest workload. Your name, email and problem details are shared with the technician.'
        : 'No technician is registered for this device type yet. Your request will still be saved and our team will assign one.';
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
    isSubmitting = true;

    const requestPayload = {
      customerName: document.getElementById('customerName').value.trim(),
      customerEmail: document.getElementById('customerEmail').value.trim(),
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
        `Ticket ${createdTicket.id} for your ${createdTicket.deviceType} (${createdTicket.deviceModel}) has been saved to the database with an estimated repair cost of ${formatINR(createdTicket.estMin)}–${formatINR(createdTicket.estMax)}.`;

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
      showToast(err.message);
    } finally {
      isSubmitting = false;
      if (submitBtn) {
        submitBtn.disabled = false;
        submitBtn.textContent = 'Submit Repair Request';
      }
    }
  });

  if (submitAnotherBtn) {
    submitAnotherBtn.addEventListener('click', () => {
      successAlert.classList.remove('show');
      document.getElementById('customerName').focus();
    });
  }

  loadTechnicians();
  await updateEstimatorAndComparison();
});
