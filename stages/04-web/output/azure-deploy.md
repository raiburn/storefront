# Web: Deploy to Azure

No code change. The web app already calls relative `/api/...` URLs, so it works unchanged when the API serves it. `npm run build` output (`web/dist`) is copied into the published API's `wwwroot` by the Deploy workflow; `src/Storefront.Api/wwwroot/` is git-ignored.

Checked: the Release build served by the published API on port 5090 rendered the shop and kept the signed-in session (the refresh cookie works on one origin).
