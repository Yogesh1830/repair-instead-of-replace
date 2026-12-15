# Deploy steps

Vercel shows the pages. Render runs the C# backend (/api).

1. Push this folder to GitHub. backend/.env is already in .gitignore; never upload it.
2. On render.com: New > Web Service > your repo. Language: Docker. Instance: Free is fine for a demo.
3. Add environment variables on Render:
   - ADMIN_USERNAME, ADMIN_PASSWORD (a strong one; the app will not start without it)
   - AUTH_SECRET (any long random text)
   - GEMINI_API_KEY, GEMINI_MODEL (for AI Diagnosis)
   - SMTP_HOST, SMTP_PORT, SMTP_USER, SMTP_PASS, SMTP_FROM (optional)
   - ENABLE_DEMO=true only if you want sample tickets and the Reset button
4. Open https://<your-service>.onrender.com/api/health. It should show "status":"ok".
5. In vercel.json replace YOUR-BACKEND-NAME with your Render service name, then commit and push.
6. Open your Vercel site, submit a test request, then sign in at /dashboard.html.

## Limits of Render's free plan
- Tickets are stored in a SQLite file that is erased on every restart or redeploy.
  To keep them, use a paid disk (set DB_PATH to a file on it) or move to a hosted database.
- The service sleeps when idle, so the first request can take about a minute.
- Outbound SMTP ports are blocked, so confirmation emails will not send.
- Registered technicians are stored in the same SQLite file, so they are also erased on every restart or redeploy.
  Set DB_PATH to a file on a paid disk (or move to a hosted database) before real technicians sign up.

## Customer accounts
- Customers create a free account (name, mobile, email, address, city, PIN code, password) from Login > Customer Login.
- A login is required only to submit a repair request. Browsing, the cost estimator and AI Diagnosis stay free.
- Customer sessions last 7 days. Set AUTH_SECRET on Render, otherwise everyone is signed out on every restart.
- Accounts live in the same SQLite file as tickets, so the free-plan warning above applies to them too.
- The assigned technician (and the admin dashboard) sees the customer's phone and address on each request.

## Technician requests
- Customers pick a technician (or "Best available") on the repair form. "Best available" chooses a technician whose
  speciality fits the device and who has the fewest open jobs, with ties broken randomly.
- The assigned technician sees the request on Login > Technician Login (new ones are marked NEW).
- If SMTP is configured and the technician gave an email, they also get an email alert.
