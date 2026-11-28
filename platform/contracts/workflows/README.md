# Workflow mẫu (G3)

Định nghĩa workflow dùng trong tài liệu và E2E (`scripts/e2e.ps1`, E12). Định dạng: `docs/architecture/WORKFLOW_MODEL.md` §2, luật validate: `docs/plan-platform-g3.md` §3.2.

```powershell
tbx wf validate platform/contracts/workflows/diamond-demo.json
tbx wf publish  platform/contracts/workflows/diamond-demo.json     # lần sau: tự thành version mới
tbx wf run diamond-demo code=0 --wait
```
