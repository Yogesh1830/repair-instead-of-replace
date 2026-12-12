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
