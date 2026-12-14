# Bàn giao các session Claude Code: hvac_ai (AI_CAD)

**Mới 14/12/2026 (máy `PC`, session `4bb74512`):** dây điện `docs/POWER_CROSS_PLAN.md` W1–W3 xong (chữ T cuối trục; chữ thập cho hai dàn lệch nhau ≤ 300 mm ở mọi chế độ nháp; `propose_routes` thêm `cross_tolerance_mm`). **Máy `Admin` có code sửa ngày 13/12 CHƯA push**: trước khi làm tiếp trên `Admin`, gộp theo mục 8 của plan đó (mục 4.2 ý 11).

**Mới 10/12/2026:** 3 điểm của `HVACDUCTLINE` (nhánh lệch nhau, nhãn chỉ ghi cỡ, nối tiếp ống cũ) đã xong trên cả hai CAD; còn thử tay: mục 4.2 ý 9.

**Cập nhật mới nhất: 04/12/2026 chiều, máy `Admin`, session `a05b8068`.** Làm xong trong ngày 04/12 (chi tiết ở mục 4.0):
- **Sửa lỗi `HVACLOADUNITS` / `HVACPLACEUNITS` thiếu cửa gió của máy giấu trần từ 9 kW** (`b6661ad`, `5c4eaf1`, thử tay T81): phần đọc cụm mẫu
  coi ống cứng `REC_` là cửa gió (điểm cuối) nên bỏ mọi thứ sau đoạn ống cứng đầu tiên. Tên cụm mẫu đổi (FCU-9…16 mẫu 1 → `2c`, FCU-22.4 / 28 → `4`, IDU → `4` / `6` / `8`).
- **Hướng dẫn nối host ChatGPT** (qua OpenAI Codex): chưa chạy bước `-WriteCodexConfig` (mục 4.0).
- **Ô nhập khoảng cách giữa các máy / máy cách tường: người dùng HOÃN** (mục 4.0).
- Session khác cùng ngày (máy `Admin`, `f196b7b5`): kế hoạch `docs/AI_EDIT_FLEX_PLAN.md` (đã duyệt, tiến độ ở mục 6 của nó):
  - **P1 xong** (`3dce7fd`, `4cbf3c6`, T78–T80): AI đặt loại phòng / W/m² / model / số máy / cách tường theo từng phòng, tool `review_read` / `review_edit` (MCP 29 tool).
  - **P2 xong** (`f19738e`, `b71c9c0`, T82–T83): `FlexDuctCore`, lệnh `HVACFLEXDUCT`, ống mềm trong cụm vẽ bằng lõi, thao tác `reconnect_flex` / `move_part`. Chỉ chạy test liên quan.
  - **Việc kế tiếp: P3 (kéo dài ống cứng, `reach_mm`), rồi P4 (AI sửa bảng tính cỡ modal) + lần chạy đủ hai CAD DUY NHẤT ở cuối P4** (người dùng dời mốc P2 để tiết kiệm usage, 04/12). Người dùng giữ Opus và effort mặc định cho agent; tài liệu chỉ sửa 2 chỗ.
  - **Quy tắc test tới khi usage tuần của người dùng được reset (04/12):** mỗi bước chỉ chạy test lõi C# và Python, KHÔNG chạy AutoCAD / ZWCAD; mọi kịch bản CAD dồn vào lần chạy đủ cuối P4. Không tự thêm bước kiểm tra nào khác mà chưa hỏi.

- **04/12 tối, máy `PC` (session `54890397`):** P3 xong (`304713a`, `9fbccae`, `bd79224`, `c8f5da9`); **P4 cũ (bảng cỡ modal) BỎ theo người dùng**; bước mới "AI sửa cửa sổ duyệt do người dùng tự mở" xong (code `73d7aad`, docs commit kế tiếp; `review_read` / `review_edit` không `review_id` + `kind`, `cad_drawing_info.review_windows`); test đã VIẾT, CHƯA chạy, dồn vào **P5** (lần chạy đủ hai CAD trên máy `Admin`, kịch bản chờ: `loadunits_reach`, `loadunits_keep_diffusers`, `bridge_review_hand_rooms`, `bridge_review_hand_loadunits`; thử tay T78-T89). Add-in PC: chỉ biên dịch vào %TEMP% (DLL `bin\x64` trên PC vẫn là bản P3 22:37).

Bản trước: 03/12/2026, máy `Admin`, session `f196b7b5`. Làm xong trong ngày 03/12:
- **U6** (`d846b98`, `8e1ebe2`): `HVACQTO` đếm máy 9 loại, dàn nóng cục bộ, hộp / cửa gió / VCD, chiều dài ống mềm. **Kế hoạch `docs/UNIT_FAMILIES_PLAN.md` xong hết (U1–U6).** Lần chạy đủ ở mốc đều qua (mục 4.0).
- **Host AI mới: Claude Code và OpenAI Codex** (`docs/AI_HOSTS_PLAN.md`, H1–H3 xong): thư mục host `C:\Users\Admin\HVAC_AI_HOST` tạo bằng `hosts\setup-ai-hosts.ps1`, chỉ dùng được tool `hvac-cad` (cấm sửa file / chạy lệnh); hướng dẫn ở mục 7 của `docs/AI_BRIDGE_GUIDE.md`; thử tay T74–T75.
- **Phím tắt lệnh CAD của người dùng** lưu trong git ở `cad_config\acad.pgp` (AutoCAD 2023, đầu file ghi các alias đã đổi và cách cài) và `cad_config\ZWCAD.pgp` (bản đã gộp cho ZWCAD 30/11).
- **Template `CAD/MEP_DWT_3.dwg` đã sửa (có `REC-UP`, `c-sec`) nằm trong git** từ `02f30c8` (agent commit kèm cả `CAD/MEP_DWT_3.bak`, ngoài ý muốn); người dùng bảo đẩy lên 03/12.
- **Git:** người dùng bảo push 03/12; `main` = `origin/main` sau lần push đó.
- Chi tiết ở mục 4.0.
- **03/12 tối, máy `PC` (session `54890397`):** máy `PC` cũng đã làm U6 song song (`1fef2e5`, `d7bc98e`, `0ee2733`, chưa push). Khi pull bị xung đột; người dùng chọn **giữ bản U6 của `Admin`**: merge `40d44e8` có cây bằng đúng `origin/main` (bỏ U6 của PC, kể cả `UnitFamilyTests.cs` và kịch bản `qto_units` / `bridge_qto_drafts`; vẫn đọc được trong các commit đó). Kiểm tra trên PC: add-in build 0 lỗi (AutoCAD 2021, OutDir tạm), core `Qto` 19,518 qua. `CLAUDE.md` sửa thêm (plan đang dùng, khoá `-Only`, lưu ý bridge sau crash). Bản template sửa riêng trên PC (02/12) bị thay bằng bản trong git.

Bản trước: 02/12/2026 tối (máy `Admin`): `HVACMEPRISER` R1–R4 (`docs/MEP_RISER_PLAN.md`), U1–U5, MCP 27 tool.

Các bản trước: 02/12/2026 (máy `PC`, session `54890397`, các việc 01–02/12 sau `e7f2ec6`). **Kế hoạch
`docs/SIZING_REVIEW_PLAN.md` đã làm xong toàn bộ:** P0, C1–C3 (30/11), D1, D2, A1, A2, B1, B2 và E (01/12). Lệnh mới 01/12:
`HVACLOADUNITS`, `HVACWATERSIZE`, `HVACDUCTCHECK`; `HVACDUCTLINE` có chế độ tính cỡ theo lưu lượng; MCP có 23 tool
(`propose_load_units`, `propose_water_sizes`, `propose_ductline` có `size_mode`). Bảng ống thép của tính cỡ nước là bảng của
người dùng (sheet "Thép hàn", DN15–DN600, thay Schedule 40; `4c7f3f1`). `CLAUDE.md` đã rút gọn (chi tiết ở `docs/COMMANDS.md`,
`docs/TESTING.md`) và có "Usage and test policy" (mục 5).
**Mới 01–02/12 (máy `PC`):** sửa lỗi người dùng báo, dòng ống đứng trong dialog `HVACQTO` không xoá được (`47f1524`, thử tay
T64); trả lời: các lệnh vẽ ống gió / ống nước chỉ vẽ mặt bằng, không vẽ trục đứng (chỉ ống ga có `HVACRISER`); người dùng yêu cầu
**trục đứng ống gió và ống nước** bằng block `REC_UP` / `c-sec` của template: đã có **kế hoạch nháp, chưa duyệt, chưa viết mã**
(mục 4.3), đang **bị chặn** vì template đã lưu chưa có hai block này.
**Git (02/12 sáng, máy `Admin`): đã push hết, `main` = `origin/main` = `dbc20b9`** cộng commit cập nhật file này. Cùng lúc đó
hai bản add-in trên máy `Admin` đã được build lại (cả hai 0 lỗi / 0 cảnh báo, ZWCAD đã đóng): `bin\Zw\Debug\net48` (bản ZWCAD
tự nạp, nay có `HVACWATERSIZE`, `HVACDUCTCHECK`, bản E và `47f1524`) và `bin\x64\Debug\net48` (bản AutoCAD). **Bước kế tiếp:** người dùng lưu `CAD/MEP_DWT_3.dwg` có `REC_UP` và `c-sec` (hoặc chỉ ra file chứa
chúng) và trả lời 9 câu hỏi ở mục 4.3; kế hoạch được duyệt rồi mới làm P0 (probe headless). Ngoài ra: thử tay T1–T64
(`docs/MANUAL_TESTS.md`), các quyết định còn mở (mục 4.1). Mục 4.0 có chi tiết.
Các bản trước: 01/12 tối (máy `PC`, `e7f2ec6`), 01/12 chiều (máy `Admin`, `1d92a79`), 01/12 sáng (máy `PC`, `5c929a4`: D1 đang
dở), 30/11 tối (`6fb88cf`).
File này tóm tắt các session Claude Code của dự án, để có thể
clone repo về máy khác và làm tiếp. Quy tắc và kiến trúc dự án nằm trong `CLAUDE.md`
(`AGENTS.md` nay chỉ trỏ sang `CLAUDE.md`; bản dài cũ là `docs/COMMAND_SPECS.md`); kế hoạch phần AI nằm trong `docs/AI_MCP_PLAN.md`, bản chi tiết của Phase 2
trong `docs/PHASE2_PLAN.md` (đã duyệt 29/11; tiến độ ở "Tiến độ" cuối mục 7), kế hoạch tính cỡ và
cửa sổ duyệt trong `docs/SIZING_REVIEW_PLAN.md` (đã duyệt 30/11; quyết định ở mục 9, tiến độ ở mục 10).
Hướng dẫn dùng cầu nối AI: `docs/AI_BRIDGE_GUIDE.md`; mọi việc thử tay còn nợ: `docs/MANUAL_TESTS.md` (T1–T64). Mô tả đầy đủ từng lệnh: `docs/COMMANDS.md`; test và
số liệu: `docs/TESTING.md`. File
này chỉ ghi phần không có ở đó: lịch sử, quyết định của người dùng, việc đang dở, và những thứ nằm
ngoài git.

## 1. Làm tiếp trên máy khác

### Trước khi rời máy hiện tại
- **Git (kiểm lại 02/12 sáng trên máy `Admin`): đã push hết, `main` = `origin/main` = `dbc20b9`, thư mục làm việc sạch**
  (trước commit cập nhật file này). Các commit 01–02/12 của máy `PC`, nay đã push:
  - `e7f2ec6` bàn giao 01/12 tối (máy `PC`);
  - `47f1524` dòng ống đứng trong dialog `HVACQTO` xoá được (chỉ `cad_addin/src/TakeoffSettingsForm.cs`, T64 trong
    `docs/MANUAL_TESTS.md`, ghi chú trong `docs/COMMANDS.md`);
  - `d91e77b` (02/12 00:36) `.vscode/settings.json`: thêm vào `chat.tools.terminal.autoApprove` của Copilot các lệnh PowerShell
    chỉ đọc dùng để đọc kết quả lớn của tool MCP mà VS Code lưu ra file `*copilot-tool-output*.txt` (gán biến, `Get-Content`,
    `ConvertFrom-Json`, `Select-Object`, …);
  - commit cập nhật file này.
- Trước đó người dùng đã push tới `1d92a79`, gồm 18 commit 01/12 sau `5c929a4` (bàn giao 01/12 sáng của máy `PC`):
  - `ceb3c68` ("gg", người dùng tự commit 07:48): **phần dở D1 của máy `PC`** (10 file sửa + `LoadUnitsCore.cs`,
    `LoadUnitsReview.cs`, `classify_vectors.json`), lỡ kèm hai file khoá `.dwl`/`.dwl2` của `CAD/C1-DHTG-...`;
  - `ac7f3a0` bàn giao máy `Admin`; `d60ccca` bỏ theo dõi `*.dwl`/`*.dwl2` và thêm vào `.gitignore`;
  - `ecb6b72`, `0c009cd`: cảnh báo cửa sổ duyệt sang tiếng Việt, các quyết định 01/12 (Q20);
  - D1: `573b31f`, `214c336` (kèm T48 ZWCAD); `b46186e` rút gọn `CLAUDE.md`, thêm `docs/COMMANDS.md`, `docs/TESTING.md`;
  - D2: `ed498fc`, `10e1701`, `9c9cfab`; A1 `d8e5572`; A2 `05f3853`; B1 `960fc20`; B2 `bd9551d`; bảng ống thép `4c7f3f1`;
    E `2a3db49`; bàn giao `1d92a79`.
- File khoá `CAD/*.dwl`/`*.dwl2` nay bị `.gitignore`: không commit, không xoá khi người dùng đang mở bản vẽ.
- Lịch sử git trước đó:
  - 30/11 tối – khuya (máy `PC`): `6fb88cf`, `9253120`; `5c701e2` thêm lại `hvac-cad` **do hiểu nhầm**, `42b18b7` hoàn tác
    (xem dưới); C3 `63f5640`, `25b49d7`, `4082f6c`, `55e0b89`; bổ sung C3 `a0b7160`, `b1b7e09`, `c17ac49`; bàn giao `5c929a4`.
  - Máy `PC` (29–30/11): đợt chỉnh MCP server, dọn tài liệu, các quyết định 29/11, Phase 2 bước 1–6 (đến `694d96c`).
  - Máy `Admin` (30/11): đổi tên lại thư mục `AI_CAD` (`a076d55`), `start.scr` nạp bản x64 (`e355408`),
    Phase 2 bước 7 (`6bf2f81` → `dcb9220`), kế hoạch `SIZING_REVIEW_PLAN` (`a33825b`, `929eace`), giai đoạn
    P0 (`c63607a`, `e58b61b`), C1 (`a1ac428`, `34528eb`, `66ba642`), C2 (`7804096`, `f673fc1`, `807ac91`, `88e96ea`),
    ghi chú "tiếp tục từ đâu" (`84ef741`).
  - **`97a8807` ("fff#", người dùng tự commit 30/11 17:57) xoá mục server `hvac-cad` khỏi `.vscode/mcp.json`**
    (file chỉ còn `"servers": {}`): đây là **quyết định có chủ ý của người dùng ngày 30/11** (thư mục repo là `AI_CAD` trên cả hai máy; server MCP của Claude Code lấy từ `.mcp.json`). **Không** thêm lại mục này, và không đề nghị thêm lại. Một agent đã hiểu nhầm và thêm lại mục này (`5c701e2`); đã
    hoàn tác ở `42b18b7`, file lại có `"servers": {}`. `.mcp.json` của Claude Code không đổi.
- **5 bản vẽ đánh giá trong `CAD/` có trong git** (thêm từ commit đầu `14d5d21`, cùng
  `MEP_DWT_3.dwg` và `P-KT_dieu chinh_2.11_HVACLOAD.csv`). **Người dùng chốt 29/11: giữ chúng
  trong git** (mục 4.1.9). Không `git rm`.
- Hai tag khôi phục HVACSTRETCH (`hvacstretch-before-s1`, `hvacstretch-before-selection`)
  **không có trong clone trên máy `PC` lẫn trên GitHub** (kiểm 29/11). Nếu còn trên máy
  `Admin`, người dùng push từ đó: `git push origin --tags`.
- **Thư mục repo là `C:\Users\Admin\AI_CAD` (người dùng chốt 29/11, đảo lại quyết định 28/11
  đổi tên thành `hvac_ai`).** Từ 29/11 các đường dẫn trong repo đã trỏ về `AI_CAD` hoặc là
  đường dẫn tương đối. Máy `PC` đã đúng thư mục này. **Máy `Admin`: đã đổi tên lại thành
  `C:\Users\Admin\AI_CAD` ngày 30/11** và đã sửa các chỗ ngoài repo còn trỏ vào `hvac_ai`:
  - khoá tự nạp AutoCAD 2023 (`HKCU\...\R24.2\ACAD-6101:409\Applications\HvacAiCadAddin`,
    `LOADER` nay là `AI_CAD\cad_addin\bin\x64\Debug\net48`, đúng thư mục của lệnh build có
    `-p:Platform=x64`; trước đó trỏ vào `bin\Debug\net48`, một DLL cũ từ 20/11);
  - khoá tự nạp ZWCAD (`register-zwcad.ps1`, trỏ vào `AI_CAD\cad_addin\bin\Zw\Debug\net48`);
  - `%APPDATA%\HvacAiCadAddin\template.settings`;
  - `git worktree repair` cho 5 worktree trong `C:\Users\Admin\hvac_ai_worktrees\`;
  - `venv`: không tạo lại được vì các MCP server đang chạy từ nó. `python.exe`, các thư viện,
    script `activate` và `pip.exe` đã chạy được; các launcher khác trong `venv\Scripts`
    (`ezdxf.exe`, `mcp.exe`, …) vẫn trỏ đường dẫn cũ nhưng repo không dùng. Muốn sạch hẳn thì
    tạo lại `venv` khi đã đóng VS Code và Claude Code;
  - memory của Claude đã chép sang `...\.claude\projects\c--Users-Admin-AI-CAD\memory\`.

  Còn lại, không cần sửa: lịch sử thư mục của hộp `NETLOAD` trong AutoCAD và ZWCAD.

### Trên máy mới
1. Clone repo vào `C:\Users\Admin\AI_CAD` (quyết định 29/11).
   ```powershell
   git clone https://github.com/uberxgrab/AI_CAD.git C:\Users\Admin\AI_CAD
   ```
   Chỉ còn 3 file có đường dẫn tuyệt đối tới thư mục này; clone ở chỗ khác thì sửa chúng:
   - `.mcp.json` (MCP server `hvac-cad` của Claude Code: `command` và `args`); chưa sửa thì
     `hvac-cad` báo `CONNECTION_CLOSED`;
   - `cad_addin\start.scr` và `cad_addin\start_zw.scr` (đường dẫn `NETLOAD`).

   Phần còn lại không phụ thuộc thư mục: hai file `.csproj` tìm `start*.scr` bằng
   `$(MSBuildThisFileDirectory)`, `.vscode/mcp.json` và `.vscode/settings.json` dùng
   `${workspaceFolder}`, script PowerShell dùng `$PSScriptRoot`, Python dùng `Path(__file__)`.
   Dời hay đổi tên thư mục repo thì phải tạo lại `venv` (bước 4).
2. Cài AutoCAD 2021–2024 (add-in build cho .NET Framework 4.8; **AutoCAD 2025 trở lên
   dùng .NET 8 nên không nạp được add-in này**), .NET SDK có targeting pack .NET
   Framework 4.8, và Python 3.12. `cad_addin\AcadDir.props` tự chọn bản đã cài theo thứ
   tự 2023 → 2021 → 2024; muốn chọn bản khác thì thêm `-p:AcadDir="..."`. Máy `PC` (không có
   2023) build và chạy test bằng **AutoCAD 2021** (chốt 29/11); máy `Admin` dùng 2023.
3. Nếu repo nằm trong thư mục người dùng khác (máy hiện tại: repo ở `C:\Users\Admin`,
   tài khoản là `pc`) thì phải cấp quyền ghi, chạy PowerShell **Run as Administrator**:
   `icacls "C:\Users\Admin\AI_CAD" /grant "pc:(OI)(CI)M" /T`.
4. Tạo môi trường Python (`requirements.txt` là UTF-16 LE có BOM; đã có `mcp==2.3.0`,
   `matplotlib` và, từ Phase 2 bước 4, `pywin32==312` cho client pipe `aitools/bridge.py`; venv
   cũ thì chạy lại lệnh `pip install` bên dưới):
   ```powershell
   py -3.12 -m venv venv
   venv\Scripts\pip install -r requirements.txt
   ```
5. Đặt danh tính git cho repo nếu máy chưa có (máy hiện tại đặt riêng cho repo:
   `git config user.name uberxgrab`, `git config user.email <email của người dùng>`).
6. Build, chạy test (lệnh đầy đủ ở mục Commands của `CLAUDE.md`):
   ```powershell
   dotnet build cad_addin\HvacAiCadAddin.csproj -p:Configuration=Debug -p:Platform=x64
   venv\Scripts\python.exe -m unittest discover -s tests
   ```
   Build có `-p:Platform=x64` ghi DLL vào `cad_addin\bin\x64\Debug\net48\`; `NETLOAD`
   đúng file đó. Từ 30/11 `start.scr` cũng nạp thư mục này (trước đó là `bin\Debug\net48`).
   Khoá tự nạp AutoCAD (`HKCU\...\Applications\HvacAiCadAddin`, `LOADER`) phải trỏ cùng thư mục;
   máy `PC` cần kiểm lại khoá của mình.
6b. **ZWCAD (tuỳ chọn, từ 28/11):** cài ZWCAD 2026 **Professional** (bản Standard không
   nạp được DLL). Máy `Admin` cài ở `D:\ZWCAD`; chỗ khác thì thêm `-p:ZwDir="..."`.
   ```powershell
   dotnet build cad_addin\HvacAiCadAddin.Zw.csproj -p:Configuration=Debug -p:Platform=x64
   powershell -File cad_addin\register-zwcad.ps1     # ZWCAD tự nạp add-in khi khởi động
   ```
7. Phần AI: server MCP `hvac-cad` của Claude Code lấy từ `.mcp.json` (mục trên). `.vscode/mcp.json` cố ý không có
   server nào: người dùng xoá mục `hvac-cad` ở `97a8807` (quyết định 30/11, mục 5); không thêm lại. Cấu hình riêng máy: chép
   `aitools_config.example.json` thành `aitools_config.json` (bị `.gitignore`). Tool chạy trên
   bản vẽ đang mở cần gõ `HVACAIBRIDGE` → `Start` trong CAD: xem `docs/AI_BRIDGE_GUIDE.md`.
8. Mở Claude Code trong thư mục repo và gửi câu mở đầu:
   > Đọc CLAUDE.md, docs/SESSION_HANDOFF.md và docs/AI_MCP_PLAN.md. Tạo lại
   > memory theo mục 6 của SESSION_HANDOFF.md, rồi báo cho tôi các việc đang dở ở mục 4.

### Những thứ không có trong git
Ghi chú 29/11: 5 bản vẽ đánh giá **không** thuộc bảng này nữa; chúng đang có trong git (xem
trên). Dòng của chúng được giữ lại để biết cần làm gì nếu người dùng quyết định bỏ chúng khỏi git.

| Thứ | Ở máy hiện tại | Trên máy mới |
| --- | --- | --- |
| Memory của Claude | `C:\Users\PC\.claude\projects\c--Users-Admin-AI-CAD\memory\` (máy cũ: `...\c--Users-Admin-hvac-ai\memory\`) | Tạo lại từ mục 6, hoặc chép nguyên thư mục |
| Lịch sử session (`*.jsonl`) | thư mục cha của memory ở trên | Không bắt buộc; có toàn bộ hội thoại, **không đưa lên git** |
| 5 bản vẽ đánh giá | `CAD\`: `P-KT_dieu chinh_2.11.dwg`, `03.Nhà chống rung2-...dwg`, `17.1 LK-E9 BV KHI THAI.dwg`, `C1-DHTG-...dwg`, `D1-DHTG-...dwg`. **Thực tế đang có trong git** (từ `14d5d21`, kèm `P-KT_dieu chinh_2.11_HVACLOAD.csv`) | Hiện có sẵn khi clone. Nếu người dùng bỏ chúng khỏi git thì chép tay; không chép các file khoá `.dwl`/`.dwl2` |
| Bộ bản vẽ thầu cơ điện (bộ đánh giá cho ống và ống gió) | `C:\Users\PC\Desktop\KLG ĐẠT\2. Mechanical Tender Drawing 20261014\` (M-0 → M-7, kèm các xref) | Chép tay nếu cần thử lại. Bản vẽ của khách hàng: chỉ xử lý trên bản sao, không đưa lên git |
| Bảng ánh xạ dự án (`mep_map`, `HVACNORM`) | `%LOCALAPPDATA%\HvacAiCad\mep_maps\*.json` | Chép nếu đã lưu bảng ánh xạ cho dự án nào; nếu không, lệnh và tool tự đề xuất lại |
| `venv/`, `cad_addin/bin`, `obj` | trong repo, bị `.gitignore` | Tạo lại ở bước 4 và 6 |
| Thiết lập các lệnh | `%APPDATA%\HvacAiCadAddin\*.settings` (HVACQTO, HVACROOMS, HVACLOAD, HVACPLACEUNITS, HVACROUTEDRAFT, HVACPLACEODU, HVACRISER, HVACNORM, HVACDUCTLINE…) | Tự tạo khi chạy lệnh |
| Cấu hình AI riêng máy | `aitools_config.json` (nếu có) | Chép từ `aitools_config.example.json` |
| Cache của MCP server | `%LOCALAPPDATA%\HvacAiCad\work\` (DXF đã chuyển, tổng quan, ảnh, log `mcp_server.log`) | Tự tạo lại |
| File tạm của HVACROOMS / HVACLOAD | `%TEMP%\HvacAiCadAddin\rooms\`, `...\load\` | Tự tạo |
| Cầu nối AI (Phase 2) | `%LOCALAPPDATA%\HvacAiCad\bridge\` (`sessions\<pid>.json`, log `log\<ngày>.jsonl`), ảnh chụp ở `...\work\bridge\<id>\`; `HVACAIBRIDGE.settings` (autostart) trong `%APPDATA%\HvacAiCadAddin\` | Tự tạo |
| Mẫu Excel tham khảo | `Desktop\vrv.xlsx`, `Desktop\chiller.xlsx` (máy cũ) | Chỉ là tham khảo |
| Phím tắt lệnh CAD | `%APPDATA%\Autodesk\AutoCAD 2023\R24.2\enu\Support\acad.pgp`; ZWCAD: `%APPDATA%\ZWSOFT\ZWCAD\2026\en-US\Support\ZWCAD.pgp` (bản sao có trong git: `cad_config\`) | Chép `cad_config\acad.pgp` / `ZWCAD.pgp` đè lên (giữ bản cũ), rồi `REINIT` (PGP) hoặc mở lại CAD |
| Thư mục host AI (Claude Code, Codex) | `C:\Users\Admin\HVAC_AI_HOST`; mục `[mcp_servers.hvac-cad]` trong `%USERPROFILE%\.codex\config.toml` | Chạy `hosts\setup-ai-hosts.ps1` (thêm `-WriteCodexConfig` để ghi cấu hình Codex) |
| Khoá tự nạp add-in cho ZWCAD | `HKCU\Software\ZWSOFT\ZWCAD\2026\en-US\Applications\HvacAiCadAddin` (máy `Admin`) | Chạy `cad_addin\register-zwcad.ps1` |
| Tài liệu .NET của ZWCAD | `D:\ZWCAD\ZWCAD_DotNet_*_2026\*.chm`; bản text đã giải nén ở `C:\scratch\zwdocs\txt_*` | Giải nén lại bằng `hh.exe -decompile` nếu cần tra |
| Log test ZWCAD và test chạy bằng script | `%TEMP%\HvacAiZwTests\<thời gian>\` | Tự tạo |

Agent con đang chạy dở **không** tiếp tục được trên máy khác; giao việc lại từ đầu.

## 2. Trạng thái hiện tại

- Nhánh `main`: đã push 03/12 theo lời người dùng (`main` = `origin/main`); thư mục làm việc sạch.
- **Người dùng chưa thử tay gì từ khi xong `HVACPIPESIZE`** (19/11). Mọi việc thử tay nằm ở
  `docs/MANUAL_TESTS.md` (T1–T64), người dùng làm một đợt vào lúc khác; Claude không nhắc thử tay
  sau từng bước. Cột "Đã thử tay" dưới đây ghi số mục T tương ứng.
- **Chạy trên cả AutoCAD và ZWCAD 2026 (từ 28/11; Phase 2 và cửa sổ duyệt kiểm trên ZWCAD ngày 30/11):**
  - Cùng một mã nguồn `cad_addin/src`, viết cho AutoCAD.
  - `cad_addin/HvacAiCadAddin.Zw.csproj` đổi namespace `Autodesk.AutoCAD` →
    `ZwSoft.ZwCAD` khi build (`ZwMap.targets` ghi bản chép vào `obj\Zw\gen`, có `#line` trỏ
    về file gốc) và tham chiếu `ZwManaged.dll`, `ZwDatabaseMgd.dll`.
  - Biên dịch thử: 0 lỗi, không phải đổi tên hàm nào, không có API nào thiếu. Chưa cần
    shim `#if ZWCAD` nào.
    Các file của Phase 2 và của cửa sổ duyệt (P0, C1, C2) cũng không cần `#if ZWCAD`; bản ZWCAD
    build 0 lỗi 0 cảnh báo và chạy test trên máy `Admin` ngày 30/11.
  - DLL ZWCAD ở `cad_addin\bin\Zw\Debug\net48\`; ZWCAD trên máy `Admin` đã được đăng ký
    tự nạp bản này.
  - **Chế độ test** (`HVACAI_TEST=1`): dialog tự bấm OK với giá trị mặc định, thiết lập
    đã lưu không bị đọc hay ghi. Không đặt biến thì lệnh chạy như cũ
    (`cad_addin/src/TestMode.cs`, `DialogHost.cs`).
- Các lệnh trong add-in:

| Lệnh | Việc | Đã thử tay trong AutoCAD? (danh sách thử: `docs/MANUAL_TESTS.md`) |
| --- | --- | --- |
| `HVACSTRETCH` | Stretch hỗn hợp; từ 20/11 chọn đối tượng như STRETCH gốc | Phần kéo đã ổn. **28/11: người dùng thử tay trên ZWCAD, không có vấn đề.** Nghiệm thu đầy đủ chưa làm (T24) |
| `HVACQTO` | Bóc khối lượng ra `.xml` theo mẫu VRV. Từ 23/11: đếm thêm SPLINE/ARC; đọc tag kích thước của HVACNORM; ống khác vật liệu ra dòng "`<mã hệ> - <mô tả>`"; ống gió nét đơn đã gắn tag được tính diện tích; ống đứng có thêm loại PPR/HDPE/uPVC thoát nước. **01/12: dòng ống đứng trong dialog xoá được** (`47f1524`: chọn dòng + Delete, nút "Xóa dòng", "Không có ống đứng"; bảng trống được lưu) | Bản có công thức chưa ghi nhận đã thử; phần mở rộng 23/11 và bản tách logic 29/11 chưa thử tay (T13, T14); xoá dòng ống đứng T64 |
| **`HVACNORM`** (23/11) | Chuẩn hoá ống và ống gió nét đơn của bản vẽ tư vấn khác: Python `mep_normalize.py` đọc nhãn, hộp thoại *layer → mã hệ*, preview, Yes. Xoá nét trùng, đưa thuộc tính về ByLayer, cắt nét tại chỗ đổi kích thước, chuyển ống trùng vật liệu BOQ sang layer `EIA_1` có sẵn, ghi tag `HVACAI_PIPE`/`HVACAI_DUCT` cho phần còn lại | Chưa (T11; đã chạy không giao diện trên bản sao M-1-07~10 và M-4-12~14) |
| **`HVACDUCTLINE`** (23–24/11; A2 01/12) | Vẽ ống gió (block `REC_`/`Round D` kèm cút, côn, tap) từ nét đơn: chọn nét của một hệ, bấm đầu quạt hoặc AHU. Từ A2: chế độ tính cỡ từ lưu lượng miệng gió (dialog thiết lập + bảng sửa cỡ) | Chưa (T12, T57–T58; đã chạy không giao diện trên bản sao M-4-12~14: 89/89 tuyến; M-4-10~11: 258/296 tuyến; kịch bản `ductline_sized`) |
| **`HVACWATERSIZE`** (01/12, B2) | Tính cỡ mạng ống nước lạnh / giải nhiệt / nóng nét đơn: chọn nét, bấm đầu nhà máy, bảng tải đầu cuối (kW, LPM) và cỡ đoạn, Apply đưa ống sang layer `EIA_1 <loại> DN<n>` (chỉ cắt chỗ đổi cỡ). Bảng ống thép của người dùng | Chưa (T59–T60; kịch bản `watersize` hai CAD) |
| **`HVACDUCTCHECK`** (01/12, E) | Chỉ đọc: kiểm block ống gió đã vẽ (cỡ, lưu lượng `HVACAI_FLOW` hoặc gõ, v, Pa/m, giới hạn của preset), in danh sách và tô xanh / vàng / đỏ tạm | Chưa (T63; kịch bản `ductcheck` trên AutoCAD) |
| `HVACCOUNT` | Cộng chiều dài line/pline trên layer `!...x...` | Bản cũ |
| `HVACDUCT`, `HVACDUCTALIGN` | Vẽ và dóng ống gió | Đã thử một phần (T22, T23) |
| `HVACPIPESIZE` | Tách một đoạn ống nước, đổi layer cỡ ống | Chưa (T16) |
| `HVACREFRIG` | Nắn tuyến ga, chèn bộ chia, sizing Daikin VRV IV | Bản có sizing chưa thử (T17, T18) |
| `HVACDRAIN`, `HVACPOWERWIRE`, `HVACCTRLWIRE` | Ống nước ngưng, dây điện, dây điều khiển | Chưa (T19–T21) |
| **`HVACROOMS`** (21/11; 30/11 mặc định qua cửa sổ duyệt) | Tìm phòng bán tự động: chọn mặt bằng, tick layer tường, Python `arch_rooms.py` chạy ngoài AutoCAD. Từ giai đoạn C1 (30/11) ghi phòng thành bản nháp trên `HVAC-ROOM-DRAFT` rồi mở cửa sổ duyệt; Commit ghi `HVAC-ROOM` như cũ. Ô "Quick" trong dialog giữ preview + Yes/No. Còn nháp từ lần trước thì hỏi `[Continue review/Discard and find again]` | Chưa (T25, T43, T44) |
| **`HVACREVIEW`**, `HVACREVIEWDO` (ẩn) (30/11, giai đoạn P0 + C1; C3: chỗ đã bít, cờ hộp KT không có X, "Recompute from walls", "Add room..."; bổ sung Q18/Q19: tính lại mang tên của dòng chỉ đổi tên, cờ "overlaps room") | Cửa sổ duyệt phòng: PaletteSet neo phải (dự phòng form không modal, `HVACAI_REVIEW_HOST=form`), cột `#`, tên, loại, m², cảnh báo (tiếng Việt từ 01/12); trỏ/chọn dòng làm sáng đường bao, nhấp đôi zoom; Rename, Room / shaft, Delete, Refresh, Commit, Cancel chạy qua lệnh ẩn `HVACREVIEWDO` (một nhóm Undo). Sửa đường bao bằng công cụ CAD. `HVACREVIEW` mở lại cửa sổ | Chưa (T41–T44, T49–T51; qua cầu nối T45–T47). Đã kiểm tự động trên ZWCAD (palette và form, cả C3: phần tự động của T48 qua 01/12), headless AutoCAD 2023 và 2021 |
| **`HVACLOAD`** (21/11) | Tải lạnh = diện tích × W/m² × hệ số; ghi `HVACAI_LOAD`, nhãn kW, CSV | Chưa (T26) |
| **`HVACLOADUNITS`** (01/12, D1) | Tải và dàn lạnh trong một cửa sổ duyệt (nháp `HVACAI_LOADDRAFT` / `HVACAI_UNITDRAFT`); Commit = `HVACLOAD` + `HVACPLACEUNITS`; dàn đã dời không bao giờ bị đặt lại (cờ + nút `Reset units`). Cầu nối: `propose_load_units` (D2) | Chưa (T52–T56). Headless hai CAD |
| **`HVACPLACEUNITS`** (21/11) | Chọn và đặt cassette `FCU-CAS-<kW> kW` theo index Daikin | Chưa (T27) |
| **`HVACROUTEDRAFT`** (21–22/11) | Vẽ nét thô ga, nước ngưng, điện từ dàn lạnh về trục kỹ thuật; từ 22/11 nối vào cổng dàn lạnh và đi theo hành lang | Chưa, cả bản 21/11 lẫn bản cổng + hành lang (T29) |
| **`HVACPLACEODU`** (22/11) | Chọn HP dàn nóng theo tổng index, chèn `ODU-n HP` | Chưa (T28) |
| **`HVACRISER`** (22/11) | Ống đứng ga nhiều tầng: index cộng dồn, cỡ ống, bộ chia, bảng tổng hợp. Chỉ ống ga: ống gió / ống nước chưa có lệnh trục đứng (kế hoạch nháp 01/12, mục 4.3) | Chưa (T30) |
| **`HVACAIBRIDGE`**, `HVACAIRUN` (ẩn) (29–30/11) | Cầu nối AI Phase 2: `[Start/Stop/Status/Autostart]` mở pipe `HvacAiCad-<pid>` cho tool MCP chạy trên bản vẽ đang mở; `HVACAIRUN` chạy các tool đề xuất (preview + Yes/No trong CAD). Từ C2 (30/11) `apply_rooms` với `review` mở cửa sổ duyệt và trả ngay `review_open` | Chưa (T1–T10, T35–T39, T45–T47; ZWCAD T32, T40). Đã kiểm headless, qua MCP stdio trên bản sao bản vẽ thật, và trên ZWCAD (suite `bridge`, cả lần chạy sống) |

- Chuỗi lệnh đầy đủ: `HVACROOMS → HVACLOAD → HVACPLACEUNITS → HVACPLACEODU →
  HVACROUTEDRAFT → HVACRISER → HVACREFRIG / HVACDRAIN / HVACPOWERWIRE → HVACQTO` (từ 01/12 `HVACLOADUNITS` làm
  `HVACLOAD` + `HVACPLACEUNITS` trong một cửa sổ duyệt; ống nước lạnh: `HVACWATERSIZE`; kiểm ống gió đã vẽ: `HVACDUCTCHECK`).
- Luồng cho bản vẽ của tư vấn khác (23–24/11): `mep_map` (trong Copilot) hoặc `HVACNORM`
  (trong AutoCAD) → `HVACDUCTLINE` cho ống gió nét đơn → `HVACQTO`.
- **Phần AI, Phase 1 đã xong (23/11):** `mcp_server.py` + gói `aitools/`, 9 tool đọc file DXF
  (tool thứ 9 là **`mep_map`**, 23/11).
  - **Đợt chỉnh 29/11 (A5, `a8db2cf`):** đánh dấu tool chỉ đọc/phá huỷ, báo tiến độ, đầu ra có
    cấu trúc (`aitools/schemas.py`), prompt mẫu `hvac_assistant`, dò thư mục cài AutoCAD qua
    registry (`AcadLocation`).
  - Chưa chạy thử trong Copilot (T15). Cách cho Copilot tự duyệt tool: mục 8.
- **Phần AI, Phase 2 xong cả 7 bước (29–30/11)**: bước 1–6 trên máy `PC`, bước 7 (ZWCAD) trên máy
  `Admin`; theo `docs/PHASE2_PLAN.md` (A7 = cách B: các lệnh thành tool cho host qua cầu nối, trên bản
  vẽ đang mở). Chi tiết và các lựa chọn của từng bước ở "Tiến độ" của file đó. Chỉ còn thử tay.

  | Bước | Nội dung | Commit |
  | --- | --- | --- |
  | 1 | Tách logic khỏi UI cho `HVACNORM` (`NormOperation`), `HVACDUCTLINE` (`DuctLineOperation`), `HVACQTO` (`TakeoffReader`, `TakeoffRun`, `TakeoffSettingsStore`); `ProposalConfirm.cs` (preview + Yes/No dùng chung) | `25f8c49`, `bdb0b8c` |
  | 2 | Lõi cầu nối không phụ thuộc CAD: `BridgeCore.cs` (NDJSON v1, hàng đợi, log JSONL, file phiên), `BridgePipeServer.cs` (pipe chỉ cho user hiện tại), `tests/BridgeCoreTests` | `807ec5c`, `ee41953` |
  | 3 | `HvacAiBridge.cs`: `HVACAIBRIDGE` `[Start/Stop/Status/Autostart]` (autostart mặc định tắt), lệnh ẩn `HVACAIRUN`, bộ điều phối Idle + timer 250 ms, tool đọc `cad_drawing_info`, `cad_selection`, `cad_tagged`, `cad_result`; `_Replay`/`_Serve` chỉ trong TestMode | `393247f`, `f529f34`, `9f90848` |
  | 4 | `BridgeHandlers.cs` (`apply_norm`, `propose_ductline`, `export_boq`), client pipe `aitools/bridge.py` (pywin32), `aitools/cad_tools.py`: 8 tool MCP (`cad_sessions`, 4 tool đọc, `propose_norm`, `propose_ductline`, `export_boq`) | `8b1e014`, `5c62936`, `d5c7593`, `b74fecf` |
  | 5 | **MVP xong:** kiểm lại mọi suite; `run-e2e-real.ps1` chạy MVP như Copilot (client MCP stdio → `mcp_server.py` → cầu nối trong accoreconsole) trên bản sao bản vẽ thầu; `docs/AI_BRIDGE_GUIDE.md`, `docs/MANUAL_TESTS.md` | `d718d10`, `284ee8c`, `efbe560` |
  | 6 | Người dùng cho làm **trước** khi thử tay MVP. Tách logic `HVACROOMS`, `HVACLOAD`, `HVACPLACEUNITS`, `HVACROUTEDRAFT` (`RoomsOperation`, `LoadOperation`, `UnitOperation`, `RouteDraftOperation`; dump lệnh gốc giống từng byte trước/sau); tool `propose_rooms` (`needs_wall_layers`), `propose_loads` (bảng W/m² tạm), `propose_units`, `propose_routes` (đích `pick`/`shaft`/điểm) | `f3d0f17`, `843d8c0`, `ecc69b1`, `0445ef2`, `2a0576c` |
  | 7 | **Máy `Admin`, 30/11.** Build hai CAD (0 lỗi, 0 cảnh báo, không `#if ZWCAD`); suite `bridge` của `run-zw-tests.ps1` (bản sinh đôi ZWCAD của `run-replay.ps1`, dùng chung `BridgeScripts.ps1` và `bridge_acad_check.py`; có hai lần chạy sống qua Idle + `HVACAIRUN`); scripted 24 tình huống trên ZWCAD; xdata đặt sau `AppendEntity` trong trình dựng tình huống; `ACAD` rỗng trên MTEXT ghi KNOWN; runner tự bấm "No" hộp "Crashed in your last running" | `6bf2f81`, `2a82a01`, `eb8ba55`, `ee977c0`, `dcb9220` |

  - **Hết Phase 2 có 21 tool MCP** (9 của Phase 1, 8 của bước 4, 4 của bước 6; C2 chỉ thêm tham số `review`
    cho `propose_rooms` và trạng thái duyệt cho `cad_result`, không thêm tool). **Từ 01/12 có 23 tool:** D2 thêm
    `propose_load_units`, E thêm `propose_water_sizes` (và `size_mode` cho `propose_ductline`). Lệnh cầu nối:
    `HVACAIBRIDGE` và `HVACAIRUN`.
  - Còn thử tay: T1–T10, T35–T39, T45–T47; ZWCAD T32, T40 (phần tự động của T31 đã qua).
    Chưa thử qua Copilot với AutoCAD thật.
- **Kế hoạch tính cỡ và cửa sổ duyệt (`docs/SIZING_REVIEW_PLAN.md`), duyệt 30/11** (quyết định Q1–Q17
  ở mục 9 của kế hoạch, tóm tắt ở mục 5 file này). Tiến độ (mục 10 của kế hoạch), P0–C2 và D1–E trên máy `Admin`, C3 trên máy `PC`. **Kế hoạch đã hoàn tất 01/12:**

  | GĐ | Nội dung | Trạng thái | Commit |
  | --- | --- | --- | --- |
  | P0 | Spike palette: `ReviewHost.cs` (PaletteSet / form / none), `ReviewPalette.cs`, kiểm R1–R10 | Xong 30/11. Quyết định: PaletteSet mặc định, form không modal dự phòng; điều kiện còn lại: PaletteSet trên AutoCAD 2023 thật (T41) | `c63607a`, `e58b61b` |
  | C1 | Cửa sổ duyệt phòng: bản nháp `HVAC-ROOM-DRAFT`, `HVACREVIEW`, `HVACREVIEWDO`, Commit / Cancel, cờ cảnh báo; mặc định của `HVACROOMS` | Xong 30/11 | `a1ac428`, `34528eb`, `66ba642` |
  | C2 | Cầu nối: `propose_rooms` `review` (mặc định true) → `review_open` + `review_id`; kết thúc muộn `committed` / `cancelled` / `abandoned` đọc bằng `cad_result`; tool thử `test_review` | Xong 30/11 | `7804096`, `f673fc1`, `807ac91`, `88e96ea` |
  | C3 | `bridges` từ Python (vẽ nét đứt đỏ, ô "Show closed openings"), cờ "hộp KT không có X", "Recompute from walls" (giữ dòng người dùng thêm/sửa), "Add room..." bằng `-BOUNDARY` (R10) hoặc polyline kín; ngữ cảnh duyệt trong xrecord `HVACAI_ROOMREVIEW` | Xong 30/11 tối trên máy `PC` (AutoCAD 2021: core 93 660, Python 115, scripted 228/32 kịch bản, spike 51, replay 285, `rooms_chain` 40/40). accoreconsole không có lệnh BOUNDARY. ZWCAD: T48 qua 01/12 (máy `Admin`) | `63f5640`, `25b49d7`, `4082f6c`, `55e0b89` |
  | C3 bổ sung | Q18: "Recompute from walls" mang id + tên của dòng **chỉ đổi tên** sang đúng một phòng tìm lại chứa điểm trong của nó (không được thì giữ dòng + cờ "name not carried"); Q19: cờ "overlaps room" ở cả hai dòng chồng nhau > 0,5 m² và > 2 % dòng nhỏ; kịch bản `rooms_review_carry` | Xong 30/11 khuya trên máy `PC` (AutoCAD 2021: core 93 888, Python 115, scripted 245/245 với 33 kịch bản, spike 51, replay 285). Không thêm file `.cs`, không `#if ZWCAD`. ZWCAD: T48 qua 01/12 | `a0b7160`, `b1b7e09`, `c17ac49` |
  | D1 | `LoadCore.Classify` + `w_per_m2_override`, lệnh `HVACLOADUNITS` | **Xong 01/12** (`573b31f`) | T52–T54 |
  | D2 | Tool cầu nối `propose_load_units` (`review_open`) | **Xong 01/12** (`ed498fc`–`9c9cfab`, mốc: ZWCAD 1 543/0) | T55–T56 |
  | A1, A2 | Tính cỡ ống gió trong `HVACDUCTLINE` (`FluidMathCore`, `FlowTreeCore`, `DuctSizingCore`, `TerminalReader`) | **Xong 01/12** (`d8e5572`, `05f3853`) | T57–T58 |
  | B1, B2 | `HVACWATERSIZE` (ống nước lạnh / giải nhiệt / nóng) | **Xong 01/12** (`960fc20`, `bd9551d`, mốc: ZWCAD 1 588/0; bảng ống của người dùng `4c7f3f1`) | T59–T60 |
  | E | Cầu nối tính cỡ (`propose_ductline size_mode`, `propose_water_sizes`), lệnh chỉ đọc `HVACDUCTCHECK`; **không** gợi ý cỡ trong `HVACDUCT` (Q7) | **Xong 01/12** (`2a3db49`; bridge ZWCAD 428/0) | T61–T63 |
- `main.py --cad-status` (29/11, `9ae637b`): `cad_addin/python_bridge.py` nay tìm DLL managed ở
  `bin\x64\Debug\net48`, `bin\Debug\net48` và `bin\Zw\Debug\net48`, báo giờ sửa của từng file;
  bỏ trường `objectarx_sdk`. Chỉ đọc file, không nạp hay mở CAD.
- **Test tự động mới nhất: 01/12, máy `Admin` (AutoCAD 2023 `accoreconsole` + ZWCAD 2026), tất cả qua, 0 lỗi.** Nguồn: mục 10
  của `docs/SIZING_REVIEW_PLAN.md` và `docs/TESTING.md`. Theo chính sách 01/12 (mục 5), chạy đủ chỉ ở mốc; giữa các mốc chỉ chạy bộ
  liên quan.
  - **Mốc cuối D2:** core **94 860**; Python 125; AutoCAD 2023 replay 324, spike 72; scripted **42 kịch bản**; ZWCAD `-Suite all`
    **1 543 qua, 0 lỗi** (scripted 297 + 8 KNOWN, bridge 398, palette 109 + 109).
  - **Mốc cuối B (mốc đầy đủ cuối cùng):** core **99 078** (10 project); Python 125; AutoCAD 2023 scripted **717 qua, 0 lỗi,
    27 KNOWN** (kèm so dump ZWCAD); ZWCAD `-Suite all` **1 588 qua, 0 lỗi** (scripted 342 + 8 KNOWN, bridge 398, palette 109 + 109).
    Build hai bản 0 lỗi 0 cảnh báo.
  - **Sau E (chỉ bộ liên quan):** Python **131**; `run-core-tests.ps1 -Only Bridge,Duct,Pipe`, `run-replay.ps1` (lần chạy
    `sized`), kịch bản mới `bridge_ductline_sized`, `bridge_watersize`, `ductcheck` trên AutoCAD, ZWCAD `-Suite bridge` 428/0. Chưa
    có lần chạy đủ sau E (không bắt buộc: E không phải mốc).
  - **Sau `47f1524` (01/12 tối, máy `PC`, AutoCAD 2021):** build add-in 0 lỗi, 0 cảnh báo; `run-core-tests.ps1 -Only Qto`
    **19 311** kiểm qua (khoá của runner là `Qto`; `-Only HvacQto` không khớp project nào). Bản ZWCAD chưa build (build lại trên máy
    `Admin`).
  - Máy `PC` (AutoCAD 2021) chưa chạy lại suite nào từ `c17ac49` ngoài core `Qto` ở trên (30/11 khuya: core 93 888, Python 115, scripted 245/33 kịch bản,
    spike 51, replay 285, `rooms_chain` 40/40). Lần chạy đầy đủ `run-e2e-real.ps1 -Drawings <bản vẽ thầu>` cuối cùng: 30/11 sáng,
    141/141 (chỉ máy `PC` có bộ bản vẽ thầu).
- **Các mốc ZWCAD trước, giữ để so sánh** (máy `Admin`):
  - 01/12 sau D1: `-Suite all` 1 485 (scripted 278, bridge 359, palette 109 + 109); core 94 797, Python 120, AutoCAD 2023
    scripted 286 (39 kịch bản), so dump hai CAD 587 qua / 24 KNOWN.
  - 30/11 sau C2: `-Suite all` 1 313 (scripted 200, bridge 359, palette 62 + 62); core 93 261, Python 111, AutoCAD 2023 scripted
    429 kèm so dump (31 kịch bản), replay 285, spike 39.
  - 30/11 sau C1: `-Suite all` 1 239 (scripted 184, bridge 301, palette 62 + 62); AutoCAD 2023 scripted 192.
  - 30/11 Phase 2 bước 7: `-Suite all` **1 077** (smoke 16, duct 516, unit 28, oduriser 33, norm 37, scripted 146
    + 9 lỗi đã biết, bridge 301); AutoCAD 2023 scripted 155/155, `run-replay.ps1` 254/254; lõi 92 643, Python 105.
    Chi tiết và các khác biệt: `docs/PHASE2_PLAN.md` ("Tiến độ", bước 7) và docs/TESTING.md ("ZWCAD 2026").
  - 28/11 (trước Phase 2): lõi 90 519 (9 project); `-Suite all` 708 (scripted 78 + 9 lỗi đã biết của
    `stretch_*`); AutoCAD scripted 85.

## 3. Lịch sử các session

| Ngày | Session | Nội dung chính |
| --- | --- | --- |
| 05/11–14/11 | `3acba7c2` | Tạo `CLAUDE.md` từ `AGENTS.md`. Làm lại HVACQTO. Thêm ống đồng `RP a-b`, công thức Excel, hệ số dự phòng, ống trục. |
| 06/11–12/11 | `648d40c6` | Khôi phục và chuyển session sang máy khác. Báo cáo bằng tiếng Việt, prompt cho agent bằng tiếng Anh. Cách để AutoCAD tự nạp DLL. |
| 06/11 | `737c13fd` | Cách chia task theo agent và session; code-review bằng agent mới. |
| 10/11–20/11 | `025d64cd` | Tạo agent `research`. Nghiên cứu công cụ AI cho CAD, MCP, Gemini, Copilot. Xem mục 7. |
| 14/11–20/11 | `f196b7b5` | **Session chính cũ.** HVACDUCT, HVACDUCTALIGN, HVACPIPESIZE, HVACREFRIG, HVACDRAIN, HVACPOWERWIRE, HVACCTRLWIRE; sửa chọn đối tượng HVACSTRETCH. |
| 18/11–20/11 | `b10065ed`, `8883f6eb`, `dcac3588`, `a46f08d0` | Usage; registry tự nạp DLL; hỏi đáp HVACREFRIG; viết bản bàn giao đầu tiên. |
| 21/11 | `be07b05a` | Đề xuất tích hợp AI qua MCP (FastMCP server, cầu nối named pipe, Claude Desktop, các phase 0–4) và nghiên cứu AI nhận dạng tường/ô mở. Xem memory `ai-mcp-integration`. |
| 21/11–23/11 | `54890397` | **Session chính hiện tại** (máy mới `PC`). `/init` sửa `CLAUDE.md`; cài Python; tầng 0 (đọc kiến trúc); HVACROOMS; HVACLOAD, HVACPLACEUNITS, HVACROUTEDRAFT (3 agent song song); HVACPLACEODU, HVACRISER, cổng dàn lạnh và đi theo hành lang (agent tuần tự); commit lên `hvac-room-chain`; kế hoạch AI 4 phase; so sánh host và giá; bảo mật; Phase 1 MCP server; review repo CAD-MCP. |
| 23/11 chiều–24/11 | `54890397` (tiếp, sau khi compact) | Khảo sát bộ bản vẽ thầu cơ điện (M-1 cấp thoát nước, M-4 ống gió). Bước 1: `mep_normalize.py` và tool `mep_map`. Bước 2: lệnh `HVACNORM` và phần mở rộng `HVACQTO`. Bước 3: lệnh `HVACDUCTLINE`. Trả lời câu hỏi bọc lệnh thành tool cho host, và cách cho Copilot tự duyệt tool. Xem mục 7.6. |
| 28/11 | `f196b7b5` (máy `Admin`, session chính cũ, tiếp sau khi compact) | **Chạy add-in trên ZWCAD 2026.** Đọc và tóm tắt 3 tài liệu .NET của ZWCAD (mục 7.7). Biên dịch thử bản sao với DLL ZWCAD: chỉ cần đổi namespace. Bước 1: project ZWCAD và script chạy test lõi. Bước 2: test nạp DLL trong ZWCAD. Bước 3: chạy lại test ghi bản vẽ trong ZWCAD. Bước 4: chế độ test bỏ qua dialog và 13 tình huống test lệnh bằng script trên cả hai CAD. Đăng ký ZWCAD tự nạp add-in. |
| 29/11 | `54890397` (máy `PC`, tiếp; từ đây sửa code, lập kế hoạch, đọc file lớn đều giao agent con) | A5: chỉnh MCP server (annotations, tiến độ, đầu ra có cấu trúc `aitools/schemas.py`, prompt `hvac_assistant`, dò `AcadLocation`; `a8db2cf`). Dọn mục cũ E: `python_bridge.py` tìm DLL managed (`9ae637b`), tài liệu (`9898519`). Người dùng chốt A7 = cách B, duyệt `docs/PHASE2_PLAN.md` với 5 câu trả lời, giữ bản vẽ `CAD/` trong git, giữ thư mục `C:\Users\Admin\AI_CAD` với đường dẫn tương đối, build trên máy `PC` bằng AutoCAD 2021 (`d725806`, `afb1974`, `164ad4c`). Phase 2 bước 1–5 (MVP). Người dùng cho biết chưa thử tay gì từ khi xong `HVACPIPESIZE`: lập `docs/MANUAL_TESTS.md`, sửa ghi chép sai "đã thử 22/11" của bốn lệnh phòng → tuyến. |
| 30/11 | `54890397` (máy `PC`, agent con) | Phase 2 bước 6 (người dùng chọn làm trước khi thử tay MVP): tách logic bốn lệnh phòng → tải → dàn → tuyến, 4 tool `propose_*` (tổng 21 tool MCP), 8 tình huống scripted, replay, E2E trên bản sao P-KT; T35–T40. Cập nhật file này. |
| 30/11 sáng | máy `Admin` (mã session không ghi lại) | Đổi tên lại thư mục thành `C:\Users\Admin\AI_CAD`, trỏ lại khoá tự nạp AutoCAD 2023 (`bin\x64\Debug\net48`) và ZWCAD, `template.settings`, `git worktree repair` (`a076d55`); `start.scr` nạp bản x64 (`e355408`). **Phase 2 bước 7:** build hai CAD, suite `bridge` cho ZWCAD (301/301), scripted 24 tình huống trên ZWCAD, `-Suite all` 1 077 qua (`6bf2f81` → `dcb9220`). |
| 30/11 | `f196b7b5` (máy `Admin`, agent con) | Ghi quyết định duyệt `docs/SIZING_REVIEW_PLAN.md` (tính cỡ ống gió / nước lạnh, duyệt phòng-tải-dàn lạnh bằng palette; chỉnh Q2, Q3, Q6, thêm Q17) và làm **giai đoạn P0** (spike palette): `ReviewHost.cs`, `ReviewPalette.cs`, `HvacReview.cs` (`HVACREVIEWSPIKE`, `HVACREVIEWDO`), `tests/ReviewSpike/`, suite `palette` của runner ZWCAD (44/44 PaletteSet và form), 23/23 headless AutoCAD 2023. R1 trên AutoCAD 2023 thật, R2, R9 chờ thử tay (T41, T42). Kết quả từng R1–R10 ở mục 10 của kế hoạch. |
| 30/11 | `f196b7b5` (máy `Admin`, agent con) | **Giai đoạn C1** của `docs/SIZING_REVIEW_PLAN.md` (duyệt phòng): `HVACROOMS` mặc định ghi bản nháp trên `HVAC-ROOM-DRAFT` rồi mở cửa sổ duyệt; `HVACREVIEW` mở lại, `HVACREVIEWDO` (ẩn) chạy các nút, Commit / Cancel; ô "Quick" trong dialog giữ Yes/No cũ. File: `ReviewCore.cs`, `RoomsReview.cs`, `HvacReview.cs` (viết lại từ spike), `ReviewPalette.cs`, `RoomsWriter.cs` (`WriteDrafts`, `CommitDrafts`), `ReviewRuntimeTest.cs`; test: `ReviewTests.cs`, 4 kịch bản `rooms_review*`, `<tên>.env` cho từng kịch bản, `HVACREVIEWTEST`. Chưa làm: C2 (cầu nối), C3. T41-T44 trong `docs/MANUAL_TESTS.md`. Đĩa C: của máy `Admin` gần đầy, xoá thư mục test cũ trong `%TEMP%` (`HvacScripted`, `HvacAiZwTests`) sau mỗi lần chạy. |
| 30/11 | `f196b7b5` (máy `Admin`, agent con) | **Giai đoạn C2** của `docs/SIZING_REVIEW_PLAN.md` (cầu nối mở duyệt phòng): `propose_rooms` có `review` (mặc định true): add-in ghi bản nháp, mở cửa sổ duyệt và trả NGAY `review_open` + `review_id`, hàng đợi rảnh; kết thúc đọc bằng `cad_result(review_id)`: `review_open` / `committed` / `cancelled` / `abandoned` (`BridgeHub.SucceedReview` / `EndReview`, `ReviewApp.Watch`). `review: false` giữ Yes/No cũ (các test cũ gọi `review=False`). Tool thử `test_review`. Test: `BridgeCoreTests`, `test_bridge.py`, `test_aitools.py`, `run-replay.ps1` lần chạy 5, suite `bridge` ZWCAD (run `servereview`, `live-review`), kịch bản `bridge_rooms_review*`, `rooms_chain`. Thử tay: T45-T47. Đĩa C: gần đầy, đặt TEMP/TMP sang `D:\hvac_tmp`. |
| 30/11 tối | `54890397` (máy `PC`, agent con) | Kéo về 20 commit của máy `Admin`; cập nhật file này (trạng thái, bảng Phase 2 và `SIZING_REVIEW_PLAN`, số test mới nhất, quyết định 30/11, mẹo) và mục "Next steps" của `CLAUDE.md`. Ghi nhận `97a8807` của người dùng xoá `hvac-cad` khỏi `.vscode/mcp.json`. |
| 30/11 tối | `54890397` (máy `PC`, agent con) | Theo yêu cầu "sửa nốt các mâu thuẫn và thêm lại hvac-cad": thêm lại `hvac-cad` vào `.vscode/mcp.json` (chạy thử stdio: 21 tool; **hiểu nhầm, đã hoàn tác ở `42b18b7`**: việc xoá ở `97a8807` là quyết định có chủ ý của người dùng); sửa số liệu cũ trong `CLAUDE.md`, `docs/AI_MCP_PLAN.md`, `docs/PHASE2_PLAN.md`, file này (ZWCAD 1313 sau C2; số kịch bản scripted thật là 31, sau C1 là 28, trước đó ghi nhầm 32 / 29). |
| 30/11 tối | `54890397` (máy `PC`, agent con) | **Giai đoạn C3** của `docs/SIZING_REVIEW_PLAN.md` ("làm tiếp giai đoạn C3"): `arch_rooms.py` trả `bridges` + `x_mark`; ngữ cảnh duyệt trong xrecord `HVACAI_ROOMREVIEW`; cửa sổ vẽ chỗ bít (nét đứt đỏ), cờ "shaft without an X mark", nút "Recompute from walls" và "Add room..." (`-BOUNDARY` hoặc polyline). Nền AutoCAD 2021 trước khi sửa đều qua. Phát hiện: accoreconsole không có lệnh BOUNDARY. Commit `63f5640`, `25b49d7`, `4082f6c`, rồi `55e0b89` (tiến độ trong kế hoạch, thử tay T48–T51, file này). Sửa tài liệu: việc xoá `hvac-cad` khỏi `.vscode/mcp.json` là quyết định có chủ ý của người dùng (lần thêm lại đã hoàn tác ở `42b18b7`). Kết quả AutoCAD 2021: core 93 660, Python 115, scripted 228/32 kịch bản, spike 51/51, replay 285/285, `rooms_chain` 40/40. ZWCAD chưa chạy (T48). |
| 30/11 khuya | `54890397` (máy `PC`, agent con) | **Bổ sung C3** theo quyết định của người dùng ("đồng ý đề xuất", Q18/Q19 của kế hoạch): "Recompute from walls" mang id + tên của dòng chỉ đổi tên sang phòng tìm lại chứa điểm trong của nó (không được thì giữ dòng + cờ), cờ "overlaps room" ở cả hai dòng chồng nhau (> 0,5 m² và > 2 %). `ReviewCore.cs`, `RoomsReview.cs`, `RoomsWriter.cs`, `BridgeHandlers.cs`; `ReviewC3Tests.cs` +76 kiểm mỗi locale; kịch bản `rooms_review_carry`. Commit `a0b7160`, `b1b7e09`, `c17ac49`. AutoCAD 2021: core 93 888, Python 115, scripted 245/245 (33 kịch bản), spike 51/51, replay 285/285. Agent đề nghị chuyển các cảnh báo của cửa sổ duyệt sang tiếng Việt; người dùng chưa quyết. Người dùng đã push đến `c17ac49`. |
| 30/11 khuya – 01/12 | `54890397` (máy `PC`, agent con) | **Giai đoạn D1** (`HVACLOADUNITS`) bắt đầu; agent **hết hạn mức usage và dừng giữa chừng** (file sửa lần cuối 30/11 khoảng 21:09; ghi chú cuối: "Now the session/app/driver file"). Để lại phần dở chưa build, chưa test, chưa commit. 01/12 sáng: tóm tắt việc đã làm và việc agent chưa xong vào file này (`5c929a4`); người dùng tự commit phần dở ở `ceb3c68` ("gg") để làm tiếp trên máy `Admin`. |
| 01/12 | máy `Admin` (agent con; mã session không ghi lại) | Bàn giao máy `Admin` (`ac7f3a0`); bỏ `*.dwl` khỏi git (`d60ccca`); cảnh báo cửa sổ duyệt sang tiếng Việt và quyết định Q20 (`ecb6b72`, `0c009cd`). **D1** từ bản dở: lệnh `HVACLOADUNITS`, test, 6 kịch bản; chạy T48 trên ZWCAD (`573b31f`, `214c336`). Rút gọn `CLAUDE.md`, thêm `docs/COMMANDS.md`, `docs/TESTING.md` (`b46186e`); chính sách usage/test. **D2** `propose_load_units` (`ed498fc`–`9c9cfab`, mốc ZWCAD 1 543). **A1** lõi tính cỡ ống gió (`d8e5572`), **A2** chế độ tính cỡ của `HVACDUCTLINE` (`05f3853`), **B1** `WaterSizingCore` (`960fc20`), **B2** `HVACWATERSIZE` (`bd9551d`, mốc 1 588; sửa runner scripted khôi phục `HVACAI_TEST_SETTINGS`). Bảng ống thép của người dùng (`4c7f3f1`). **E** `propose_water_sizes`, `size_mode`, `HVACDUCTCHECK` (`2a3db49`): kế hoạch hoàn tất. Bàn giao `1d92a79`. Người dùng push tới `1d92a79`. |
| 01/12 tối | `54890397` (máy `PC`, agent con) | Kiểm git sau các việc của máy `Admin` và cập nhật file này (không build, không chạy test theo chính sách usage): bỏ các ghi chép "D1 dở", số test cũ và danh sách việc đã xong (`e7f2ec6`). |
| 01/12 tối – 02/12 | `54890397` (máy `PC`, agent con) | **Người dùng báo: dòng ống đứng trong dialog `HVACQTO` không xoá được.** Nguyên nhân: grid `EditMode=EditOnEnter` và không có ô đầu dòng, nên Delete chỉ xoá một ký tự; các dòng được nhớ trong `%APPDATA%\HvacAiCadAddin\HVACQTO.settings` (dòng `shaft=`). Sửa `TakeoffSettingsForm.cs`: `EditOnKeystrokeOrF2`, hiện ô đầu dòng, chọn nhiều dòng; bấm ô chữ / ô đầu dòng chọn cả dòng, Delete xoá dòng; nút "Xóa dòng" và "Không có ống đứng"; bảng trống được lưu (không còn dòng `shaft=`) nên lần sau mở ra trống; bấm ô "Loại ống" mở danh sách (Delete không làm gì ở đó). Build AutoCAD 2021 0 lỗi 0 cảnh báo, core `Qto` 19 311; ZWCAD chưa build; T64 (`47f1524`). **Trả lời:** các lệnh vẽ ống gió / ống nước không vẽ trục đứng (mục 4.3). **Yêu cầu mới:** trục đứng ống gió / ống nước bằng block `REC_UP` / `c-sec` của template: kế hoạch nháp `HVACMEPRISER` (chưa duyệt, chưa viết mã), bị chặn vì template đã lưu không có hai block (mục 4.3). `d91e77b`: Copilot tự duyệt PowerShell chỉ đọc khi đọc kết quả lớn của tool MCP. Cập nhật file này. |
| 02/12 | `f196b7b5` (máy `Admin`, agent con) | `HVACMEPRISER` R1–R4 (`docs/MEP_RISER_PLAN.md`); kế hoạch các loại máy `docs/UNIT_FAMILIES_PLAN.md` U1–U5; MCP 27 tool; bàn giao `ce3194a`, người dùng push tới đó. |
| 03/12 | `f196b7b5` (máy `Admin`, agent con) | U6 (`d846b98`, `8e1ebe2`, mốc chạy đủ qua). Người dùng thấy Copilot yếu: kế hoạch host AI `docs/AI_HOSTS_PLAN.md` (chọn Codex thay cho connector ChatGPT web), H1–H3 (`1d4f2b0`, `37ae409`, `f495d29`, `26a3a20`). Ước lượng token của host Claude Code: mở phiên khoảng 20–30 nghìn token (phần lớn là phần nền của Claude Code; brief 12 KB khoảng 4–5 nghìn), mô tả 27 tool khoảng 19 nghìn nếu nạp hết (Claude Code chỉ nạp tool được dùng). Lưu phím tắt CAD vào `cad_config\`; push theo lời người dùng. |
| 04/12 | `f196b7b5` (máy `Admin`) | `/init`: rút gọn `CLAUDE.md` 32,8 KB → khoảng 25 KB (bảng lệnh mỗi lệnh một câu, phần bổ sung sang `docs/COMMANDS.md`; quyết định `HVACSTRETCH` sang `docs/COMMANDS.md`; sự kiện API template và số test sang `docs/TESTING.md`); `AGENTS.md` 106 KB chuyển thành `docs/COMMAND_SPECS.md`, `AGENTS.md` mới chỉ trỏ sang `CLAUDE.md` (cho Codex). |
| 03/12 chiều | `5673cecc` (máy `PC`, agent con) | Hỏi đáp chuỗi phòng → tải → đặt máy → đi ống nháp (tải lấy từ xdata `HVACAI_LOAD`; `HVACPLACEUNITS` không có nháp, dùng `HVACLOADUNITS` để dời máy trước khi Commit; code chưa có khái niệm tầng, `Shaft` lấy shaft gần nhất trên cả bản vẽ; hành lang nhận theo tên phòng; mái không được nhận diện; giải thích từng dòng dialog `HVACROUTEDRAFT`). **Pick cổng kết nối theo model**: nút "Pick ports from a unit..." trong dialog `HVACROUTEDRAFT` (`f6e12a4`, T76) và tham số `pick_ports` = none / missing / all của `propose_routes`, gộp vào tool có sẵn theo ý người dùng, vẫn 27 tool (`ac15e1a`, T77). Quyết định mới: mọi kế hoạch có mục "AI host" (mục 5). |
| 04/12 | `f196b7b5` (máy `Admin`, agent con) | Kế hoạch `docs/AI_EDIT_FLEX_PLAN.md` (AI sửa bảng / cửa sổ duyệt, tải và máy theo từng phòng, ống mềm `HVACFLEXDUCT`, nối dài ống cứng; `c0f64f2`, trả lời Q1–Q3 `92cbebb`); P1 xong (`3dce7fd`, `4cbf3c6`: 29 tool MCP, `review_read` / `review_edit`, `offset_mm` theo phòng; T78–T80). P2 xong (`f19738e`, `b71c9c0`: `FlexDuctCore`, `HVACFLEXDUCT`, `reconnect_flex` / `move_part`; T82–T83). Sáng: template `CAD/MEP_DWT_3.dwg` bị lưu 09:53 với các cột cụm mẫu `FCU-2.2…28 kW` dời sang trái khoảng 13,9 m (và thêm một `FCU-16 kW` xoay 180°), `unit_profiles.json` không đổi; khôi phục về bản trong git theo lời người dùng, bản bị dời lưu ở `C:\Users\Admin\Documents\MEP_DWT_3_backup_2026-12-04_1019.dwg`. Người dùng phàn nàn usage: mốc chạy đủ dời về cuối P4, rồi tới khi reset usage tuần mỗi bước chỉ chạy test lõi C# + Python. |
| 04/12 chiều | `a05b8068` (máy `Admin`, agent con tách từ phiên) | Hỏi đáp công cụ và host: tóm tắt 27 tool; hướng dẫn nối ChatGPT qua Codex (máy đã cài Codex 0.158.0 và đăng nhập ChatGPT, nhưng `~/.codex/config.toml` chưa có `hvac-cad`). Người dùng báo `HVACLOADUNITS` thiếu cửa gió của máy giấu trần ≥ 9 kW: chẩn đoán bằng lệnh `TPLDIAG` (DLL tạm, chạy accoreconsole trên bản sao template), sửa `AssemblyExtractor` (`b6661ad`, `5c4eaf1`, T81). Yêu cầu ô khoảng cách giữa máy / cách tường: hoãn. |
| 04/12 tối | máy `Admin` (mã session không ghi lại) | `docs/AI_EDIT_FLEX_PLAN.md` P3 xong (`304713a`, `bd79224`: kéo dài ống cứng `REC_` trước rồi ống mềm, `reach_mm`, `move_unit` / op `move_unit` có `keep_diffusers`); P4 cũ (bảng modal) người dùng bỏ; P4 mới xong (`73d7aad`: `review_read` / `review_edit` không cần `review_id` cho cửa sổ người dùng tự mở, dùng `kind`); P5 = lần chạy đủ hai CAD duy nhất, còn chờ trên máy `Admin`. |
| 05/12 | máy không ghi lại | Sửa `HVACLOADUNITS` (`8ebd2fd` danh sách Model theo họ máy của dòng; `049a530`, `4fe34e0` vị trí cửa gió). Kế hoạch khoảng cách máy `docs/UNIT_SPACING_PLAN.md` S0–S7 xong (`4b78fde` … `5cc5930`: `wall_mm` / `gap_along_mm` / `gap_across_mm` / `rows`, ô Var. dạng danh sách; quyết định: máy giấu trần không có khoảng cách tường mặc định); S8 kịch bản + S9 chạy hai CAD còn chờ trên máy `Admin`. |
| 05/12 – 06/12 | `76f36aa6` (máy `PC`) | Kế hoạch `docs/REVIEW_REOPEN_PLAN.md` (`HVACREVIEW` mở lại phòng đã Commit) V1–V5 xong (`739a8f5`, `d695004`, `a23b7d1`, `e638131`, `67dd59c`, review sửa lỗi `6f46464`, kịch bản + tài liệu `a48d370`). Sửa hai lỗi người dùng báo trong `HVACLOADUNITS` (`2c3023b`): Gap L / Gap W / Rows trở về mặc định khi Enter; W/m² trong `HVACAI_LOAD` bị đưa về 180. Quy tắc mới về agent (Opus / Sonnet, review diff). |
| 06/12 | `76f36aa6` (máy `PC`, tiếp) | Kế hoạch hướng quay hàng máy `docs/UNIT_FACING_PLAN.md` (`e1194e3`, `2caee43`) F0–F4 xong (`5de1beb`, `de4646c`, `01c6a62`, `f75ee16`, `09e5635`): block cassette mới của template, `row_facing` same / face / back cho máy giấu trần và cassette. Cùng ngày, ngoài phiên này: `598a7ff` (nháp tuyến kết thúc ở cổng máy cũ), `6bce2bf` (T102 qua trên AutoCAD), `d3cb35f` / `5e322f4` (hệ số nước ngưng mặc định 6 L/h mỗi HP). |
| 05/12 – 06/12 tối | `5673cecc` (máy `PC`, agent con Sonnet) | Sửa Model > 7,1 kW trong `HVACLOADUNITS` (`8ebd2fd`); cửa gió lệch ngang (`049a530`) và cửa gió cấp / hồi cách đều máy (`4fe34e0`); điều tra phía hồi không rút ống cứng: lỗi `IsStraightRec` ở FCU 22,4 / 28 kW biến thể 4, chưa quyết (`f9b8386`, mục 4.1 ý 15). Thứ tự phòng và mã theo tầng `docs/ROOM_ORDER_PLAN.md` O0–O4 (`811b3e3` … `b0bd3fc`, mã `101`, khung `HVAC-FLOOR`, Commit đánh lại mã, T107–T110). Build lại `bin` 22:20. |
| 07/12 | `4bb74512` (máy `PC`; luồng chính chỉ điều phối agent con, xem lại diff rồi commit) | `/init`: rút gọn `CLAUDE.md` (Next steps mỗi plan một dòng, quy tắc test chỉ chạy suite liên quan, chi tiết pipeline Python sang `docs/COMMANDS.md`). Bảng `HVACREVIEW` / `HVACLOADUNITS` giữ vị trí cuộn sau khi sửa (`1509cc3`, T113). `HVACLOADUNITS` sửa nhiều dòng một lần (Shift / Ctrl, bấm chuột vào dòng đã chọn giữ nhóm, một undo group; `c7d5535`, T114). `docs/DUCTLINE_FIX_PLAN.md` L1–L8: cửa gió giữa đoạn ống (`IsDiffuserName`), côn thu cách chân rẽ / cửa gió 50 mm, ống mềm tới mọi đầu cuối (L 1500, cột Flex D), tham số `propose_ductline` (`87581e4`…`b38e2a0`, T115–T117). |
| 13/12 – 14/12 | `4bb74512` (máy `PC`, tiếp) | Người dùng báo dây điện nháp ra chữ L thay vì chữ thập và lỗi ở chữ T cuối trục. Nguyên nhân: Corridor (mặc định khi có phòng) không thể tạo chữ thập; máy vẽ tay lệch nhau dọc trục. `docs/POWER_CROSS_PLAN.md`: W1 chữ T cuối trục trong `HVACPOWERWIRE` + sửa lỗi dàn mất dây (`1616342`, `e0139d3`, T138); W2 chữ thập cho cặp lệch ≤ `CrossToleranceMm` 300 ở mọi chế độ, sửa bộ dựng Corridor (`431c8fd`); W3 test + `cross_tolerance_mm` (`0c5e60e`, T139); mục 8 gộp với máy `Admin` (`f13fc0c`). |

## 4. Việc đang dở

### 4.0 Tiếp tục từ đâu (06/12 tối, máy `PC`, session `5673cecc`)

**Trạng thái git:** mọi thứ đã commit trên `main`. `origin/main` = `e525d2b`; 52 commit tới `b0bd3fc` (và commit handoff này) chưa
push (người dùng tự push). Phần dở duy nhất: `CAD/MEP_DWT_3.dwg` đang sửa (không phải do Claude; agent không đụng vào, không commit).
Add-in AutoCAD đã build lại vào `bin\x64\Debug\net48` lúc 22:20 06/12 sau khi người dùng đóng AutoCAD (gồm O0–O4 và các sửa cửa gió).
Máy `PC` không có ZWCAD:
**`bin\Zw` phải build lại trên máy `Admin`** (`dotnet build cad_addin\HvacAiCadAddin.Zw.csproj -p:Configuration=Debug -p:Platform=x64`).
Server MCP `hvac-cad` phải khởi động lại (khởi động lại Claude Code) để thấy `floor_gap_mm` / `floor`.

**Còn chờ (trên máy `Admin`, một lần chạy đủ hai CAD):** P5 của `docs/AI_EDIT_FLEX_PLAN.md`, S8 + S9 của `docs/UNIT_SPACING_PLAN.md`,
và các kịch bản chưa chạy lần nào: `review_reopen`, `review_reopen_cancel`, `bridge_rooms_reopen`, `bridge_rooms_reopen_cancel`,
`bridge_rooms_reopen_refused` (V5), `loadunits_reach`, `loadunits_keep_diffusers` (P3), `bridge_review_hand_*` (P4),
`units_ducted_rows_face`, `units_ducted_rows_back`, `units_cassette_rows_back`, `loadunits_set_facing` (F4; sau lần chạy đầu thêm toạ độ,
góc quay cassette và khe vào kết quả mong đợi). Block cassette mới (F0) đổi điểm chèn và cổng ống: **tạo lại** kết quả mong đợi
`routedraft`, `bridge_routes`; **xem lại** `refrig`, `drain`, `ctrlwire`, `odu_local` (đoạn ống trong block vẽ tới x = −185). Hai kịch bản
`review_reopen*` kết thúc review qua đường "cửa sổ mở bằng tay" của bridge giống `bridge_review_hand_rooms`: nếu đường đó hỏng thì
chúng hỏng theo. `known-failures.json` có 4 mục so sánh AutoCAD / ZWCAD mới (vô hại; người dùng đã bỏ bước `-ZwDump` từ 02/12).
**Mã phòng theo tầng (O1–O4) đổi mã `R<n>` / `U<n>` thành `101`…:** tạo lại kết quả mong đợi của mọi kịch bản có mã phòng
(`rooms_*`, `review_*`, `bridge_rooms_*`, `rooms_review_*`, `load_then_units`, `units_*`, `loadunits_*`, `bridge_units*`,
`bridge_load_units*`, `routedraft`, `bridge_routes`); danh sách trong `docs/ROOM_ORDER_PLAN.md` phần tiến độ.
**Thử tay:** T84–T110 (T99–T101 mở lại phòng; T102 đã qua; T103–T105 hướng quay hàng máy; T107–T110 tầng và mã phòng) trong
`docs/MANUAL_TESTS.md`, người dùng làm một đợt; không hỏi sau từng bước.

**Người dùng chưa quyết (06/12):** cửa gió / ống phía hồi của cụm máy giấu trần, mục 4.1 ý 15. Đề xuất nhỏ chưa trả lời: hiện
`floor_warnings` (khung trùng số tầng, text không có số) trên cửa sổ review hoặc dòng lệnh; hiện chỉ AI đọc qua `review_read`.
**Chú ý:** O1–O4 (gồm ghi xdata và đánh lại mã khi Commit ở O2) do agent Sonnet làm và CHƯA được review diff ở luồng chính, trái quy tắc
05/12 (mục 5, "Cách làm với agent"); nên review `99d3979..b0bd3fc` (nhất là `RoomsWriter.cs` Commit / `RemapUnitRoomIds`) trước khi thử tay.

**Đã xong 06/12 tối (máy `PC`, session `5673cecc`): thứ tự phòng và mã theo tầng** (`docs/ROOM_ORDER_PLAN.md`, O0 `811b3e3`, O1
`99d3979`, O2 `445535c`, O3 `f837f44`, O4 `b0bd3fc`). Quyết định người dùng 06/12:
- Danh sách `HVACREVIEW` / `HVACLOADUNITS` xếp theo tầng (trái → phải, trên → dưới), trong tầng theo hàng trên → dưới, trái → phải;
  dòng đang chọn giữ theo key. Trước đó danh sách theo thứ tự đọc từ bản vẽ (nháp vẽ thêm nằm cuối, mã `U<n>`) và `arch_rooms.py`
  xếp `-y, x` trên cả bản vẽ nên các tầng xếp theo X bị xen kẽ.
- Tầng: khung polyline kín trên layer `HVAC-FLOOR` do người dùng vẽ (AI không vẽ), số tầng = số nguyên đầu tiên trong text / mtext
  trong khung (`T3`, `TẦNG 3`, `3F`); ngoài khung thì gom theo khoảng cách khung bao < `floor_gap_mm` = **4000 mm** (người dùng giảm từ
  6000), sửa ở dòng "Floors apart (mm)" của hộp thoại `HVACROOMS`. Hai khung trùng số / text không số: cảnh báo, đánh số theo thứ tự.
- Mã phòng **`<tầng><2 chữ số>`** (101, 102, 201; >99 phòng thì 3 chữ số), người dùng chọn cho ngắn. Cấp một chỗ
  (`RoomsOperation.UsableRooms`) cho `HVACROOMS`, Yes/No, "Recompute from walls", AI; `arch_rooms.py` vẫn trả `R<n>` và C# đổi lại.
  Trong review mã đã cấp không đổi; nháp mới lấy số kế tiếp của tầng chứa nó.
- **Commit đánh lại mã theo tầng** (người dùng chọn), kể cả phòng mở lại, bỏ qua số của phòng đã Commit ngoài review
  (`RoomsWriter.SurvivingRoomIds`). Cập nhật cùng transaction: `HVACAI_ROOM` của polyline và nhãn (nhãn cũ tìm theo mã cũ trước khi ghi),
  `HVACAI_PLACED` / `HVACAI_UNITPART` / `HVACAI_UNITDRAFT` / `HVACAI_UNITPARTDRAFT` của phòng mở lại (`RoomsWriter.RemapUnitRoomIds`).
  `HVACAI_LOAD`, `HVACAI_DRAFT`, `HVACAI_ODU` không giữ mã phòng. Giới hạn: chạy lại `HVACROOMS` (không mở lại) trên phòng đã có máy thì
  mã có thể lệch như trước.
- AI: `review_read` có `floor` mỗi dòng (rooms và load_units) và `floor_warnings`; `propose_rooms(floor_gap_mm)` (100–100000); không
  thêm tool. `found.rows` của Python bỏ mã `arch_rooms`.
- Test: Rooms 1 632, Load 1 794, Unit 35 760, Bridge 3 039; Python 160. Chưa chạy CAD.

**Cũng 05/12 – 06/12, session `5673cecc`:** sửa danh sách Model của `HVACLOADUNITS` theo họ máy từng dòng (`8ebd2fd`); cửa gió ở đầu
ống mềm chỉ dời dọc trục gió (`049a530`) và cửa gió cấp / hồi cách đều máy (`4fe34e0`, T91); điều tra phía hồi không rút ống cứng
(mục 4.1 ý 15).

**Đã xong 05/12 – 06/12 (máy `PC`):**
1. **`HVACREVIEW` mở lại phòng đã Commit** (`docs/REVIEW_REOPEN_PLAN.md`):
   - Chọn polyline `HVAC-ROOM` có `HVACAI_ROOM` (pickfirst, hoặc lệnh hỏi chọn khi chưa có nháp) → chuyển sang `HVAC-ROOM-DRAFT`
     TẠI CHỖ (giữ handle, `HVACAI_ROOM`, `HVACAI_LOAD`), lưu ảnh chụp (`ReviewSnapshot`) trong xrecord ngữ cảnh (phiên bản 2).
   - Commit: phòng về `HVAC-ROOM`, nhãn cũ bị xoá (tìm theo id cũ trong `HVACAI_ROOM`, chỉ nhãn trong khung bao biên dạng cũ nới ¼ cạnh lớn),
     kW tính lại khi biên dạng đổi, chỉ cảnh báo về máy (không sửa máy). Phòng mở lại không hợp lệ ở lại làm nháp và GIỮ nhãn cũ.
   - Cancel: khôi phục biên dạng (kể cả khi người dùng xoá hẳn: unerase; số đỉnh đổi), mỗi phòng một transaction lồng; phòng không
     khôi phục được giữ ảnh chụp để Cancel lại.
   - "Recompute from walls" giữ ảnh chụp; review chỉ có phòng mở lại thì báo không có lớp tường.
   - AI: `propose_rooms(reopen=true)` trên vùng chọn pickfirst → `review_open`; từ chối khi đã có nháp, khi không chọn phòng nào,
     hoặc khi `review=false`.
   - Review V1–V4 ở luồng chính tìm ra lỗi nghiêm trọng: Commit phòng mở lại ném `eWasErased` (nhãn cũ bị xoá rồi mở lại trong
     `EraseEarlier`), Recompute làm mất ảnh chụp (Cancel xoá luôn phòng đã Commit); đã sửa ở `6f46464`. Core Rooms 1 425 qua.
2. **`HVACLOADUNITS`** (`2c3023b`): `WithAssembly` không ghi Gap L / Gap W / Rows (chỉ số 11–14) vào thẻ nháp nên Enter làm mất giá trị;
   phòng có `HVACAI_LOAD` giờ giữ loại phòng cũ (nếu có trong bảng) và W/m² cũ (`LoadCore.PriorOverride`; khác bảng thì thành giá trị
   người dùng sửa). `HVACLOAD` (lệnh gõ) chưa đọc W/m² cũ: đã đề xuất, người dùng chưa yêu cầu.
3. **Hướng quay hàng máy** (`docs/UNIT_FACING_PLAN.md`, F0–F4), chỉ cho máy giấu trần và cassette (họ khác: bỏ qua kèm ghi chú):
   - F0: người dùng đổi block `FCU-CAS-<n> kW` / `IU-CAS <n> kW` trong template (thân 950 × 950, điểm chèn = giữa cạnh −X = chỗ nối ống,
     đoạn ống tới x = −185). Kích thước và tâm thân đọc từ định nghĩa block trong bản vẽ (`UnitFootprint`), catalog dự phòng
     `CentreX` = 475; cổng tuyến của `HVACROUTEDRAFT` cho cassette = điểm chèn, hướng −X. Template đã commit.
   - F1: `row_facing` = `same` (mặc định, như cũ) / `face` (đầu hai hàng quay vào nhau) / `back` (đuôi quay vào nhau), áp dụng từ 2 hàng.
     Dùng chung `gap_across_mm` (không có `gap_rear_mm`), mặc định 3000 mm khi quay. Khe đo: máy giấu trần từ mép cửa gió (quy tắc
     05/12; phía sau không có cửa gió hồi thì lấy cửa gió cấp gần nhất); cassette từ thân máy. `back` không có `wall_mm` thì cụm nằm
     giữa chiều sâu phòng. Thứ tự ưu tiên như khoảng cách (dòng review > cài đặt dự án > hồ sơ loại phòng); `same` ở cài đặt dự án
     coi như chưa đặt.
   - F2: thẻ nháp `HVACAI_LOADDRAFT` thêm chỉ số 15 (0 same / 1 face / 2 back); cột "Huong" trong `HVACLOADUNITS`, ô chọn trong hộp
     thoại `HVACPLACEUNITS`; bridge nhận `row_facing`; op `set_facing` của CAD dùng trường chuỗi `facing`.
   - F3: MCP `propose_units` / `propose_load_units` / `rooms[].row_facing`, profile; AI gửi `{"op":"set_facing","value":"face"}`,
     Python đổi sang `facing`. F4: 4 kịch bản (chưa chạy), T103–T105, `CLAUDE.md`.
   - Test: Unit 35 760, Load 1 782, Bridge 3 012 kiểm tra; Python 159 qua. Chưa chạy CAD.

### 4.0a Ghi chú cũ 04/12 chiều (máy `Admin`)

**Kế hoạch đã duyệt còn dở:** `docs/AI_EDIT_FLEX_PLAN.md` P3 (kéo dài ống cứng, `reach_mm`) và P4 (AI sửa bảng tính cỡ modal; lần chạy
đủ hai CAD DUY NHẤT ở cuối P4), chỉ làm khi người dùng bảo. P1, P2 xong (xem phần đầu file). **Tới khi usage tuần của người dùng
reset: mỗi bước chỉ chạy test lõi C# + Python, không chạy AutoCAD / ZWCAD, không tự thêm kiểm tra.** Không có phần dở chưa commit.
`origin/main` = `f798883`; mọi commit 04/12 (từ `4b4301c`) chưa push.

**Đã xong 04/12 chiều (máy `Admin`, session `a05b8068`):**
1. **Lỗi thiếu cửa gió của máy giấu trần ≥ 9 kW** (người dùng báo trong `HVACLOADUNITS`; cùng phần đọc nên `HVACPLACEUNITS` và tool AI cũng bị):
   - Nguyên nhân trong `AssemblyExtractor` (`UnitAssemblyCore.cs`): insert trên lớp gió không phải hộp / VCD đều bị coi là cửa gió (điểm cuối,
     không tìm tiếp), kể cả ống cứng `REC_`, nên mọi thứ sau đoạn ống cứng đầu tiên bị bỏ. Ngoài ra VCD block động `HVAC_VCD` (tên `*U…`) không được
     nhận, và phạm vi tìm 9 m cắt mất đuôi cụm IDU. Lỗi có từ bản Python gốc; bảng đối chiếu test được lập từ chính kết quả sai đó nên test không thấy.
     Template không có lỗi (38 cụm đọc ra giống bảng 02/12).
   - Sửa (`b6661ad`): phân loại theo tên thật của block (`REC_` / `Round D` = ống, tên chứa `VCD` = VCD), phạm vi tìm 25 m (IDU-180k / 200k dài khoảng 21 m);
     lập lại `tests/UnitCoreTests/template_entities.json` (990 thực thể) và `unit_assemblies_golden.txt`.
   - Số chi tiết trước → sau: FCU-9.0 / 11.2 / 14 / 16 mẫu 1: 11 → 19 (tên mới `2c`, 2 cấp + 2 hồi); FCU-22.4 / 28: 4 → 40 (`4`, 4 cấp + 4 hồi);
     IDU-100k: 2 → 20 (`4`); IDU-120k / 160k: 4 → 32 (`6`); IDU-180k / 200k: 4 → 42 (`8`). 27 cụm còn lại không đổi.
   - Hệ quả: phòng có `variant` "1" (phòng ngủ, hành lang, khác) gặp máy ≥ 9 kW hoặc IDU sẽ có cảnh báo "Không có cụm "1"" rồi lấy mẫu gần nhất;
     có thể sửa `unit_profiles.json` nếu người dùng muốn (chưa hỏi). Cụm lớn hơn nên phòng nhỏ có thêm cảnh báo "cửa gió nằm ngoài phòng" và rút ngắn.
   - Test: core Unit 3 897, Qto 19 518; ZWCAD `-Suite unit` 105; 6 kịch bản `units_ducted*` / `loadunits_ducted*` / `qto_units_ducted`
     59 / 0 trên cả AutoCAD và ZWCAD. Thử tay T81.
   - **DLL:** `bin\x64` build lại 04/12 14:57. **`bin\Zw` CŨ (03/12 09:09)**: ZWCAD của người dùng đang mở khoá DLL; đóng ZWCAD rồi
     `dotnet build cad_addin\HvacAiCadAddin.Zw.csproj -p:Configuration=Debug -p:Platform=x64`.
   - Công cụ chẩn đoán `TPLDIAG` (liệt kê từng cụm mẫu, chi tiết được nhận và chi tiết bị bỏ kèm lý do) chỉ nằm trong scratchpad của session, không ở git.
     Muốn dùng lại: một DLL accoreconsole link `UnitAssemblyCore.cs`, `UnitPlacementCore.cs`, `LoadCore.cs`, `UnitPlacementWriter.cs`,
     `TemplateImport.cs`, `TestMode.cs` như `tests/UnitCoreTests/Acad/UnitAcadTests.csproj`.
2. **Ô khoảng cách (người dùng HOÃN, chưa có kế hoạch duyệt).** Người dùng không muốn chỉnh ống mềm nữa; muốn trong cửa sổ `HVACLOADUNITS` có ô khoảng cách
   giữa các máy và khoảng cách cassette / FCU giấu trần tới tường. Hiện trạng: khe giữa các máy cố định 300 mm (`UnitPlacer.UnitGap`); cassette cách tường 600 mm
   chỉ sửa trong dialog `HVACPLACEUNITS` ("Wall clearance"); FCU giấu trần cách tường = `offset_mm` theo loại phòng trong `unit_profiles.json` (P1 của
   `AI_EDIT_FLEX_PLAN` đã cho AI sửa `offset_mm` theo phòng). Đề xuất đã nêu: một hàng 3 ô + nút Set trong cửa sổ, nhớ giá trị, thêm vào `HVACPLACEUNITS` và
   tool AI, bỏ cột Flex. Câu hỏi còn mở: khoảng cách mép–mép hay tâm–tâm; ô FCU trống = theo loại phòng; bỏ hẳn cột Flex?; máy treo tường giữ sát tường.
   Nên gộp với P2/P3 của `AI_EDIT_FLEX_PLAN` khi làm.
3. **Host ChatGPT:** chỉ qua OpenAI Codex (connector ChatGPT web không nằm trong kế hoạch). Máy `Admin`: Codex 0.158.0, đã đăng nhập ChatGPT, thư mục host có sẵn
   nhưng brief cũ hơn `mcp_server.py`; `~/.codex/config.toml` **chưa có** `hvac-cad`. Bước còn lại (người dùng tự chạy hoặc bảo AI chạy):
   `powershell -File C:\Users\Admin\AI_CAD\hosts\setup-ai-hosts.ps1 -Claude -Codex -WriteCodexConfig`, rồi `codex mcp list`, rồi
   `cd C:\Users\Admin\HVAC_AI_HOST; codex -s read-only` (T75).
4. **Số thử tay:** T81 dùng cho lỗi trên; kế hoạch `AI_EDIT_FLEX_PLAN` P2 phải lấy số từ T82.

**Đã xong 03/12 chiều (máy `PC`, session `5673cecc`):**
1. **Pick cổng kết nối theo model máy** (thay cho cổng cassette giả định):
   - `HVACROUTEDRAFT` (`f6e12a4`): nút "Pick ports from a unit..." → chọn block máy → pick cổng ga, điểm chỉ hướng ra (Enter =
     không), cổng nước ngưng (Enter = như cổng ga) → dialog mở lại với dòng mang đúng tên block (thắng dòng họ máy như `FCU-CAS`).
     Điểm đổi về toạ độ riêng của block (xoay, scale, mirror). Chỉ lưu khi bấm OK. Hàm dùng lại:
     `RouteDraftOperation.PickPorts`, `RoutePorts.ToBlock` / `ToBlockDirection` / `FromWorld` / `Upsert`.
   - `propose_routes` (`ac15e1a`): `pick_ports` = `none` (mặc định, như cũ) / `missing` / `all`; CAD tô sáng một máy mỗi model và
     hỏi pick; quy tắc lưu ngay (bấm No vẫn giữ); Esc bỏ qua model; kết quả thêm `ports` (picked / rule / insertion). Vẫn 27 tool.
   - Kết quả (AutoCAD 2021): core Route 46 869 + Bridge 2 742, Python `test_bridge` / `test_aitools` / `test_ai_hosts` 82,
     scripted `routedraft` + `bridge_routes` 16 / 0, replay 354 / 0, build 0 lỗi 0 cảnh báo. ZWCAD chưa build (máy `PC` không có).
   - **Add-in trong `bin\x64` trên máy `PC` là bản cũ**: AutoCAD đang mở khoá DLL, agent build vào scratch. Build lại khi đóng
     AutoCAD; trên máy `Admin` build lại cả `bin\x64` và `bin\Zw`.
   - 4 test `test_ai_hosts` lỗi trên máy `PC` vì PowerShell chặn script; qua khi đặt `PSExecutionPolicyPreference=Bypass`.
   - Thử tay T76 (dialog), T77 (`propose_routes pick_ports`).
2. **Ý tưởng đã đề xuất, chưa có kế hoạch duyệt** (chỉ làm khi người dùng chọn):
   - **Khung tầng** `HVAC-FLOOR` (tên, cao độ, điểm tham chiếu, loại tầng điển hình / mái): `Shaft` và chế độ hành lang chỉ xét
     cùng tầng, báo lỗi khi chọn máy hai tầng; `HVACRISER` / `HVACMEPRISER` lấy điểm tham chiếu từ khung.
   - **Vùng vẽ tay** `HVAC-ODU-ZONE` (chỗ đặt dàn nóng trên mái) và `HVAC-ROUTE-ZONE` (vùng ưu tiên đi ống).
   - Quy tắc cổng cho các họ máy khác cassette (treo tường, giấu trần...) chưa có mặc định: nay người dùng tự pick.

**Đã xong 03/12 (máy `Admin`):**
1. **U6** (`d846b98`, tài liệu `8e1ebe2`): `HVACQTO` / `export_boq` đếm máy 9 loại, dàn nóng cục bộ, hộp gió / cửa gió / VCD, chiều dài ống mềm theo dây cung (xdata `HVACAI_UNITPART`); thử tay T73.
   - **Mốc chạy đủ (không `-ZwDump`):** core 104 586, Python 138 (143 sau phần host), ZWCAD `-Suite all` 1 874 / 0 lỗi, AutoCAD scripted 529 / 0, replay 354, DuctAcad 516.
   - Hai bản add-in tự nạp (`bin\x64`, `bin\Zw`) build lại 03/12 09:09, đã có R1–U6.
2. **Host AI** (`docs/AI_HOSTS_PLAN.md`, H1–H3):
   - `hosts\setup-ai-hosts.ps1 [-Target] [-Claude] [-Codex] [-WriteCodexConfig]` tạo `C:\Users\Admin\HVAC_AI_HOST`: `CLAUDE.md` = `AGENTS.md` (brief tiếng Việt 12 KB sinh từ `mcp_server.hvac_assistant()`), `.mcp.json`, `.claude/settings.json` (cấm Edit / Write / Bash / PowerShell / NotebookEdit, cho 13 tool chỉ đọc chạy không hỏi), lệnh `/hvac`, `.codex/config.toml` (sandbox chỉ đọc).
   - Codex 0.158.0 đã cài. Mục MCP chỉ vào `~/.codex/config.toml` khi người dùng chạy với `-WriteCodexConfig` (có bản sao lưu). Tài khoản ChatGPT miễn phí có dùng được Codex không: chưa chắc.
   - Thử tay T74 (Claude Code), T75 (Codex). Lần chạy `claude` đầu tiên trong thư mục host phải duyệt server `hvac-cad`.
3. **Phím tắt CAD** vào `cad_config\` (xem mục 1, "Những thứ không có trong git"). Trong `acad.pgp` hai dòng `CC *CIRCLE` và `DS *DIMSTYLE` thiếu dấu phẩy nên AutoCAD bỏ qua; người dùng chưa quyết có sửa không.
4. **Template:** `CAD/MEP_DWT_3.dwg` đã sửa (02/12 12:36) vào git ở `02f30c8` cùng `CAD/MEP_DWT_3.bak` (26 MB, bản cũ 07/04); commit đó vốn chỉ để thêm `docs/AI_HOSTS_PLAN.md`, agent stage nhầm. Người dùng bảo đẩy thư mục `CAD` lên 03/12.

**Đã xong 02/12 (máy `Admin`):**
1. **Trục đứng `HVACMEPRISER`.** Kế hoạch, quyết định và tiến độ ở `docs/MEP_RISER_PLAN.md`.
   - Block `REC-UP` (tên thật có gạch ngang, `Distance1` = cạnh theo Y, `Distance2` = cạnh theo X) và `c-sec` (tỉ lệ = đường kính ngoài).
   - Khe hở mép–mép: gió 50 / ngưng 50 / ga 0 / nước 100 mm.
   - Cách vách: gió, ngưng, ga 50 mm; nước 100 mm.
   - Các bước:
     - R1 lõi (`ae9c8ac`);
     - R2 lệnh (`b059c82`);
     - R3 `HVACQTO` đọc `HVACAI_MEPRISER`, `HVACRISER` có tuỳ chọn cặp ga + lỏng `c-sec` (`1f51395`, `4567b4e`);
     - R4 tool `propose_risers` (`3eb95cc`).
2. **Điều tra hai lỗi ZWCAD ở mốc R3:**
   - `bridge_watersize`: ZWCAD giữ pickfirst sau replay. Sửa kịch bản ở `b5b606d`.
   - "68 block ống gió không đọc được": không lặp lại; 4 lần chạy đều 516/516 với template mới. Template mới là DWG 2007 (AC1021), cả hai CAD đọc tốt.
3. **Các loại máy mới, `docs/UNIT_FAMILIES_PLAN.md`.** Quyết định ở mục 1 và 3 của kế hoạch, tiến độ ở mục 6.
   - **U1 (`3bff236`):** 9 loại máy:
     - VRV: cassette, treo tường `FCU - WALL -`, giấu trần `FCU-2.2…28 kW`;
     - cục bộ: `IU-`, `IU-CAS`, `IU-Ap tran`, `IU-TU DUNG`, treo tường `HVAC-WALL MOUNTED UNIT FOR SCHEMATIC`, `IDU-` package;
     - ghép dàn nóng cục bộ: luôn bản mặt bằng `OU-NIV` / `OU-HP` / `OU-<BTUH>`.
   - **U2 (`0dbfa89`):** cụm mẫu (hộp, cửa gió, VCD, ống mềm) và `unit_profiles.json` (loại phòng → loại máy, biến thể, ống mềm, cách vách).
   - **U3 (`d7ef6b8`, `cb45999`):** đặt dàn treo tường ở vách giáp WC / ban công, dàn giấu trần trong phòng; chép cụm từ template theo handle; bảng `HVACLOADUNITS` có cột Loại máy / Biến thể / Ống mềm.
   - **U4 (`e1d284b`, `b98665a`, `2930b8a`, `b527887`):**
     - cụm mẫu đọc thẳng từ MEP_DWT lúc chạy (bỏ `unit_assemblies.py` / `.json`);
     - phòng nông thì rút ngắn theo thứ tự người dùng chọn: ống cứng → bỏ hộp cấp nếu có côn thu → ống mềm;
     - `HVACPLACEODU` có chế độ cục bộ (bấm từng điểm / rải theo đường).
   - **U5 (`63cc6ef`, `42e1407`, `3eb95cc`, `63e75e8`):**
     - `propose_units` / `propose_load_units` nhận loại máy, biến thể, ống mềm theo phòng;
     - tool mới `move_unit`, `get_unit_profiles` / `set_unit_profile`, `propose_risers`.
   - **Giới hạn đã biết:** `MOVE` tay một máy nháp không kéo theo cụm (chỉ `move_unit` và thao tác dời trong bảng mới kéo theo); thân máy giữ chỗ khi rút ngắn.
4. **Quyết định cách làm (02/12):**
   - Tận dụng tối đa code và công cụ có sẵn.
   - Bỏ hẳn bước so sánh AutoCAD với ZWCAD (`-ZwDump`).
   - Mỗi lúc chỉ chạy một bộ test CAD: một lần chạy song song đã làm chết một phiên ZWCAD.

#### Việc agent chưa làm xong (thật sự còn lại)

1. ~~Build lại add-in khi CAD đã đóng~~ **Xong 03/12 09:09** (cả `bin\x64` và `bin\Zw`, có R1–U6).
2. **`run-e2e-real.ps1` vẫn bắt buộc `-Drawings`** (`[Parameter(Mandatory = $true)]`, chưa sửa), kể cả khi chỉ chạy
   `-Run rooms_chain` (không dùng bản vẽ thầu): tạm đưa một thư mục chứa hai bản sao `MEP_DWT_3.dwg` tên `M-1-07 ...dwg` /
   `M-4-12 ...dwg` (chúng chỉ được DXFOUT). Lỗi nhỏ, chỉ sửa khi người dùng muốn.
3. **Chưa có lần chạy đủ sau E** (E không phải mốc theo chính sách 01/12; các bộ liên quan đã qua, mục 2). Máy `PC` (AutoCAD 2021)
   chưa chạy lại suite nào từ `c17ac49` ngoài core `Qto` sau `47f1524`; chỉ chạy khi có việc trên máy `PC` chạm tới phần đó.

Đã xong, bỏ khỏi danh sách: D1 (`573b31f`, từ bản dở `ceb3c68`), T48 phần tự động trên ZWCAD (01/12, không cần sửa mã), cảnh báo
cửa sổ duyệt sang tiếng Việt (`ecb6b72`, Q20), file `.dwl` ra khỏi git (`d60ccca`), dòng ống đứng `HVACQTO` xoá được (`47f1524`).

#### Trạng thái chung

- **Lựa chọn còn mở của từng giai đoạn** (D1 a–c, D2 a, A2, B2 a–h, E a–e): mục 10 của kế hoạch, cuối từng phần. Đều là mặc định
  đang chạy, chỉ đổi khi người dùng muốn. Đáng để người dùng biết: bảng ống thép nay tới DN600 (B2 (a) ghi DN300 là trước
  `4c7f3f1`); `HVACDUCTCHECK` hỏi một lưu lượng chung cho ống không có tag; tool tính cỡ chỉ đưa số vào bảng, người dùng chọn cỡ.
- **Chờ người dùng xác nhận:** PaletteSet hay form làm mặc định trên AutoCAD (tuỳ T41 / R1; R2, R9 quyết định chi tiết giao diện).
  Các số "chưa xác nhận" còn lại của kế hoạch (bước cỡ gió, dãy cỡ tròn EN 1506 (14/12: thay bằng dãy 100…1250 bước 50 mm), "giữ chiều cao", hệ số đồng thời) là mặc định
  để kỹ sư duyệt (cuối mục 9 của kế hoạch).
- **Trên máy `PC`** (không có ZWCAD): hai script scripted / spike mặc định AutoCAD 2023, thêm
  `-Acc "C:\Program Files\Autodesk\AutoCAD 2021\accoreconsole.exe"`. Phần ZWCAD (`run-zw-tests.ps1`) chỉ chạy được trên máy `Admin`.
- **Việc dọn dẹp trên máy `Admin`:**
  - `D:\hvac_tmp` chứa đầu ra test của agent và có thể xoá (người dùng chưa trả lời).
  - Ổ C gần đầy (01/12 sáng còn 5,8 GB, 98 %): khi chạy test, đặt `TEMP`/`TMP` sang `D:\hvac_tmp` (mục 8).
  - Khoá tự nạp ZWCAD: kiểm `LOADER` = `C:\Users\Admin\AI_CAD\cad_addin\bin\Zw\Debug\net48\HvacAiCadAddin.dll`; gỡ
    (`register-zwcad.ps1 -Unregister`) trước khi chạy `run-zw-tests.ps1` và đăng ký lại sau.
  - `.vscode/mcp.json` không có server nào là quyết định có chủ ý của người dùng (mục 5); không thêm lại.
- **Bản build cũ (trước `47f1524`, ví dụ bản ZWCAD tự nạp chưa build lại) vẫn không xoá được dòng ống đứng.** Cách tránh: xoá các
  dòng `shaft=` trong `%APPDATA%\HvacAiCadAddin\HVACQTO.settings`, hoặc nhờ AI gọi `export_boq(shaft_pipes=[])` (bảng ống đứng trống cho lần xuất đó).
- **Thử tay:** T1–T64 trong `docs/MANUAL_TESTS.md`; mới 01/12: T52–T54 (`HVACLOADUNITS`), T55–T56 (`propose_load_units`),
  T57–T58 (`HVACDUCTLINE` tính cỡ), T59–T60 (`HVACWATERSIZE`), T61–T63 (cầu nối tính cỡ, `HVACDUCTCHECK`), T64 (`HVACQTO` xoá dòng
  ống đứng, AutoCAD và ZWCAD; nằm trong phần 2 của file).

### 4.1 Chờ người dùng
Mục đã xong giữ một dòng để số mục không lệch (`docs/PHASE2_PLAN.md` tham chiếu mục 4.1.7).

1. **Bảng W/m² của người dùng.** `heat_load_table.json` đang là giá trị giữ chỗ (phòng ngủ
   150, khách 180, văn phòng 180, họp 250, sảnh 150, nhà hàng 250, bếp 250, khách sạn
   170, cửa hàng 200, gym 220, khác 180; hệ số 1,1). Có bảng thật thì chỉ thay file JSON.
   Tool `propose_loads` luôn báo `table_is_placeholder`.
2. **Vị trí cổng nối thật của cassette.** Template không có dấu cổng; `HVACROUTEDRAFT` và
   `propose_routes` đang giả định cổng ga (475, −300), cổng nước ngưng (475, −650) theo toạ độ
   block, ống ra theo +X. Sửa được trong hộp thoại của lệnh.
3. ~~Danh sách lỗi khi thử 22/11~~ **Bỏ:** không tồn tại (người dùng chưa thử tay các lệnh đó).
4. **Quyết định cho Phase 3:** có làm khung chat trong AutoCAD không (lệnh `HVACAI`, khung dock,
   mục 7.4), và có tạo tài khoản **Claude API** (nạp trước, đặt giới hạn chi phí, ví dụ
   $30/tháng) không. Copilot Free không có API cho ứng dụng tự viết. Khi bắt đầu Phase 3 còn phải
   xác nhận đáp án phòng của 5 bản vẽ đánh giá (`docs/AI_MCP_PLAN.md`).
5. ~~Duyệt đợt chỉnh `mcp_server.py` (A5)~~ **Xong 29/11** (`a8db2cf`).
6. ~~Kế hoạch Phase 2 (A6)~~ **Đã duyệt 29/11** với 5 câu trả lời (mục 5, "Phần AI"); bước 1–6 xong.
7. ~~Cách bọc `HVACNORM`, `HVACDUCTLINE`, `HVACQTO` thành tool cho host (A7)~~ **Chốt 29/11: cách B**,
   qua cầu nối Phase 2 trên bản vẽ đang mở; người dùng tự chọn điểm gốc ống gió, preview và Yes/No
   ở trong CAD. Cách A (`process_drawing` chạy accoreconsole headless trên bản sao) bị bỏ.
8. **Duyệt tên hạng mục BOQ đã đề xuất** cho ống khác vật liệu: PPR PN10, hoặc PN20 cho
   nước nóng; HDPE PE100 PN10; uPVC Class 2; inox SUS; thép; đồng. Cấp áp lực hiện là
   hằng số trong `TakeoffClassifier.DescribePlumbing`, chưa sửa được trong hộp thoại.
9. ~~Có giữ các bản vẽ trong `CAD/` ở git không~~ **Chốt 29/11: giữ trong git** (mục 1). Không
   `git rm`; vẫn không thêm bản vẽ khách hàng mới.
10. **Việc người dùng tự làm:**
    - ~~Push các commit 02/12–03/12~~ người dùng bảo push 03/12 (gồm template `CAD/MEP_DWT_3.dwg` đã sửa, có `REC-UP`, `c-sec`).
    - **Host AI:** chạy `hosts\setup-ai-hosts.ps1 -Codex -WriteCodexConfig` nếu muốn dùng Codex, đăng nhập Codex; lần đầu mở `claude`
      trong `C:\Users\Admin\HVAC_AI_HOST` thì duyệt server `hvac-cad` (T74–T75).
    - ~~Push `e7f2ec6`, `47f1524`, `d91e77b`~~ đã push (tới `dbc20b9`). Các commit 29/11–01/12 tới `1d92a79` đã push. Nếu hai tag `hvacstretch-before-*` còn trên máy
      `Admin`: `git push origin --tags` từ đó.
    - **Thử tay** theo `docs/MANUAL_TESTS.md` (T1–T64, có "Lộ trình ngắn đề xuất"), một đợt vào lúc khác. Claude không nhắc
      thử tay sau từng bước; việc thử tay mới thì thêm vào file đó.
    - **Build lại bản ZWCAD tự nạp trên máy `Admin`** sau khi đóng ZWCAD (mục 4.0, ý 1; gồm cả `47f1524`).
    - **`.vscode/mcp.json`:** người dùng xoá mục `hvac-cad` ở `97a8807`: đây là **quyết định có chủ ý của người dùng ngày 30/11** (thư mục repo là `AI_CAD` trên cả hai máy; server MCP của Claude Code lấy từ `.mcp.json`). **Không** thêm lại mục này, và không đề nghị thêm lại. Lần thêm lại nhầm
      (`5c701e2`) đã hoàn tác ở `42b18b7`.
    - **Khởi động lại Claude Code** (cho `hvac-cad` trong `.mcp.json`) để server MCP nối lại và thấy đủ 23 tool (01/12 tối, session trên máy `PC` còn thấy 21: chưa có
      `propose_load_units`, `propose_water_sizes`).
    - ~~Chuẩn bị máy `Admin` cho bước 7~~ **Xong 30/11.**
11. **Kế hoạch `docs/SIZING_REVIEW_PLAN.md`:** ~~duyệt~~ **Đã duyệt 30/11** (mục 5). Mã `SE` / `PE`
    (Q17), ngưỡng cờ, các lựa chọn mở của C1/C2/C3 và ngôn ngữ cảnh báo: người dùng đã chốt 01/12 (Q20).
    Q18/Q19 (bổ sung C3) đã chốt 30/11 (mục 5). **Kế hoạch đã làm xong 01/12**; lựa chọn còn mở của D1–E: mục 4.0.
12. ~~Trục đứng ống gió / ống nước~~ **Xong 02/12** (mục 4.0; `docs/MEP_RISER_PLAN.md`).
13. ~~U6 của `docs/UNIT_FAMILIES_PLAN.md`~~ **Xong 03/12** (mục 4.0).
14. **Phím tắt:** có sửa hai dòng thiếu dấu phẩy `CC *CIRCLE`, `DS *DIMSTYLE` trong `acad.pgp` không (mục 4.0, ý 3).
15. **Cửa gió và ống của cụm máy giấu trần (05/12–06/12, máy `PC`; người dùng CHƯA quyết, không tự làm).** Bối cảnh: `049a530` cửa gió
    ở đầu ống mềm chỉ dời dọc trục gió (trước đó dời theo dây cung xiên nên lệch ngang); `4fe34e0` cửa gió cấp cách đều máy, cửa gió hồi
    cách đều máy (một hàng mỗi phía; ống mềm xiên nhất = chiều dài profile, các ống khác ngắn hơn; ống < 300 mm thì cả hàng lùi ra kèm
    cảnh báo; `AssemblyPlacer.RoleRows`, `ChordShortenedBy` tìm bằng chia đôi). Ba điểm còn chờ:
    - **a. Ống cứng phía hồi không được rút / kéo.** Người dùng thấy "Phòng nông: rút ngắn ống gió cứng phía cấp" mà không bao giờ có phía
      hồi. Điều tra (agent, chỉ đọc): (1) đặt áp tường thì phía hồi quay vào tường, cách `offset_mm` tính tới cửa gió hồi
      (`DuctedPlacement.Place`, `UnitAssemblyCore.cs` ~1301–1325), nên phòng chữ nhật chỉ phía cấp vượt: đúng; (2) phía hồi hầu hết mẫu
      không có ống cứng (biến thể 0: chỉ hộp gió; 1 / 2 / 2b / 2c: hộp + ống mềm + cửa gió, ghi chú là "rút ngắn ống mềm phía hồi"; IDU
      4 / 6 / 8: không có phía hồi); (3) **lỗi thật ở FCU 22,4 / 28 kW biến thể 4**: `IsStraightRec` (~1054–1060) chỉ nhận `REC_` khi
      `sin(rel) * s >= 0.99` (chiều phía cấp); `REC_` phía hồi xoay 90 nên bị loại, `ExtendRigid` (~1068–1078) cùng lỗi. Sửa: nhận cả hai
      chiều; vì điểm chèn các `REC_` này ở đầu xa máy, giảm `LengthMm` co về phía máy nên phải dời block; kiểm trên template thật và trong
      CAD. Lựa chọn đã đưa: **(a)** sửa lỗi này, **(b)** giữ nguyên, chỉ đổi ghi chú phía hồi cho rõ. Thêm: fixture
      `tests/UnitCoreTests/template_entities.json` không có `length_mm` của `REC_` nên test lõi không bao giờ chạy tới bước rút ống cứng
      (cả phía cấp); thử nháp: biến thể 1 phòng phía hồi sâu 1500 mm rút ống mềm tới 300 mm vẫn thừa 450–510 mm. Nháp điều tra (không
      trong repo): `%TEMP%\claude\...\scratchpad\p\`.
    - **b. IDU lớn (biến thể 4 / 6 / 8):** cửa gió cấp nối tiếp dọc ống cứng dài (y 3,1–19,3 m), nên `4fe34e0` tách hàng khi hai cửa gió
      cách nhau quá `RowGapMm` = 1000 mm theo trục (mỗi hàng cách đều máy). Giữ như vậy, hay ép một hàng (ống mềm 10–16 m, vượt giới hạn)?
    - **c. Xác nhận** quy tắc "ống mềm dài nhất = chiều dài profile" (thay vì ngắn nhất / trung bình), và khi thử T91 xem cửa gió có đúng ý.

### 4.2 Việc kỹ thuật
1. **Không còn việc đã duyệt mà chưa làm.** Phase 2, `docs/SIZING_REVIEW_PLAN.md` (P0–E), `docs/MEP_RISER_PLAN.md` (R1–R4),
   `docs/UNIT_FAMILIES_PLAN.md` (U1–U6) và `docs/AI_HOSTS_PLAN.md` (H1–H3) đã xong. Ý tưởng nhỏ đã nêu (chưa làm): rút gọn brief
   host 12 KB và mô tả dài của các tool để host tốn ít token hơn. Việc mới cần người dùng chọn, và việc lớn cần kế hoạch được duyệt trước (cho cả hai CAD). Ứng viên, theo `CLAUDE.md`
   "Next steps": sửa `HVACSTRETCH` chỉ theo lỗi người dùng báo; schema MEP chung trước khi mở rộng bóc khối lượng; thay bảng W/m²
   khi có bảng thật; dữ liệu lỗi gán nhãn trước AI dự đoán (Phase 3); các lỗi nhỏ ở mục 4.0. Mỗi việc giao một agent; chạy test theo
   chính sách 01/12 (mục 5). Phần ZWCAD chỉ chạy được trên máy `Admin`; trên máy `PC` làm được phần AutoCAD 2021 và lõi.
2. **Thử tay: mọi mục nằm ở `docs/MANUAL_TESTS.md`** (T1–T64, theo thứ tự ưu tiên, 11 phần: cầu nối MVP T1–T10, bước 6
   T35–T39, ba lệnh gốc T11–T15 và T64 (`HVACQTO` xoá dòng ống đứng), lệnh cũ hơn T16–T30, ZWCAD T31–T34, T40, T48, duyệt phòng T41–T47, C3 T49–T51,
   `HVACLOADUNITS` T52–T54, `propose_load_units` T55–T56, tính cỡ gió T57–T58, nước T59–T60, phase E T61–T63). Không ghi lại
   danh sách ở đây.
3. **Giới hạn của chuỗi bản vẽ tư vấn khác (23–24/11), chưa sửa:**
   - `mep_map`/`HVACNORM`: các nhánh lặp kiểu "điển hình" không có nhãn thì không đoán
     được kích thước. Mức "thấp" (lấy kích thước qua chỗ rẽ nhánh) có thể gán cỡ ống chính
     cho nhánh nhỏ, nên người dùng phải soát preview. Dải chú giải layer 3 m vẫn bị
     `HVACQTO` đếm nếu quét chọn trúng.
   - `HVACDUCTLINE`:
     - nhánh quá ngắn so với tap cộng cút, hoặc chỗ vòng gấp hơn 170°, thì không vẽ (giữ nét đơn, báo đỏ);
     - ở T chia đôi (bullhead), nhánh còn lại không có tap;
     - nhánh xiên không có tap;
     - tap có thể chồng lên côn khi ống chính đổi cỡ ngay tại chữ T;
     - chiều tap luôn hướng về phía gốc.
   - Ống gió nét đơn chỉ được gắn tag, **không** đổi layer, để khỏi đếm hai lần khi
     `HVACDUCTLINE` vẽ block. Đây là quyết định của Claude, đã báo người dùng.
4. **Giới hạn đã biết, chưa sửa:**
   - Không gian mở bị gộp thành một phòng; người dùng tách bằng nét `HVAC-ROOM-SPLIT`.
   - Tên phòng là chữ dài nhất trong phòng, có khi nhặt nhầm ghi chú cửa.
   - Ô mở > 1800 mm và tường nét đơn có thể làm phòng rò.
   - Tuyến hành lang: các dàn lạnh trong cùng phòng thường nối tiếp nhau trong phòng;
     tăng chi phí trong phòng gần như không đổi, cần quy tắc mới.
   - `HVACRISER` ước tính chiều dài tương đương bằng chiều cao tầng 3600 mm.
   - Các lệnh vẽ ống gió / ống nước (`HVACDUCTLINE`, `HVACWATERSIZE`, `HVACROUTEDRAFT` và tool cầu nối của chúng) chỉ vẽ mặt bằng,
     không vẽ trục đứng; chỉ ống ga có `HVACRISER` (kế hoạch nháp ở mục 4.3).
   - Template chỉ có `ODU-6 HP`…`ODU-24 HP` (HP chẵn); không có cassette 2,2 kW và 8,0 kW
     (người dùng bỏ qua việc thêm).
   - MCP server: tổng quan bản vẽ lớn mất tới khoảng 2 phút lần đầu (có cache); bản vẽ
     MEP (C1, D1) không tự nhận ra mặt bằng; layer có tiền tố `$1$` chưa được làm sạch.
   - Cầu nối: chưa đo thời gian chờ tối đa thật của Copilot khi người dùng trả lời preview chậm
     (đã có `pending` + `cad_result`); rủi ro khác ở `docs/PHASE2_PLAN.md`, "Rủi ro".
5. **ZWCAD, còn lại (sau bước 7):**
   - Chưa có tình huống test bằng script cho `HVACNORM`, `HVACPLACEODU`, `HVACRISER` (trên cả hai
     CAD). `rooms`, `load`, `units`, `routedraft` đã có từ 30/11 và dùng `HVACAI_TEST_SETTINGS`.
   - **Lỗi đã biết, chỉ khi chạy bằng script trên ZWCAD:** khi một lệnh đang chạy, ZWCAD bỏ
     dấu xuống dòng đầu tiên của chuỗi `SendStringToExecute`, nên HVACSTRETCH gửi thành lệnh
     lạ `_.STRETCH_C`. Ngoài ra `PointMonitor` đọc vị trí chuột, không đọc điểm nhập từ
     script. Người dùng thử tay thì chạy đúng, nên chưa thêm shim. Cầu nối (`_.HVACAIRUN `) và cửa
     sổ duyệt (`_.HVACREVIEWDO `) **không** bị lỗi này (kiểm 30/11): chúng chỉ gửi khi `CMDACTIVE` = 0
     và chuỗi không có dấu xuống dòng. Dùng thật (lệnh gõ chen) vẫn cần thử tay (T32).
   - Phần Python (`drawings.py`, MCP tool `convert_dwg`) vẫn dùng `accoreconsole` của
     AutoCAD để đổi DWG sang DXF. ZWCAD không có console chạy ngầm.
   - Sau test `norm`, ZWCAD không tự thoát; script tắt đúng tiến trình đó 25 giây sau khi
     log xong. Chưa rõ nguyên nhân.
6. **Việc tồn từ trước:** lệnh bóc van, bóc thiết bị qua attribute; schema MEP chung; dữ liệu
   lỗi gán nhãn cho AI (Phase 3).
7. Đề xuất giảm usage cũ (18/11): `model: sonnet` cho agent `research` và
   `CLAUDE_CODE_SUBAGENT_MODEL=sonnet`, người dùng đã dừng. Cách tiết kiệm hiện hành: giao việc
   cho agent con (mục 5, "Git và cách làm việc").
8. **Người dùng yêu cầu 06/12, ghi lại để sửa sau (chưa làm, chưa lập kế hoạch).** Mạng nháp có chỗ giao 4 đường (hai nhánh
   đối diện nhau đổ vào trục chính tại cùng một điểm, ví dụ hai dàn đối xứng qua trục):
   - `HVACREFRIG`: dịch hai nhánh vào trục chính về **cùng một phía**, mỗi nhánh một khoảng cách khác nhau, sao cho đủ chỗ đặt
     **hai bộ chia ga** (refnet) riêng; hiện cleaner chỉ nhận chữ T và báo lỗi ở chữ thập.
   - `HVACDRAIN`: ống nước ngưng **không dịch**; chỉ vát 45° cả hai nhánh sao cho hai điểm vát chạm trục chính ở **hai điểm khác
     nhau** (hiện chữ thập 4 ống không được xử lý, giữ nguyên như vẽ).
   - Liên quan: từ 06/12 dây điện đã xử lý chữ thập hai dàn đối diện (móc ngược + móc thường, T106, `docs/COMMANDS.md`); bản
     nháp ống ga / nước ngưng của `HVACROUTEDRAFT` vẫn tránh chữ thập. Đây là thay đổi luồng lệnh: cần kế hoạch được duyệt
     (hai CAD, AI host) trước khi sửa.
   - Cũng để sau (06/12): `HVACWATERSIZE` nước giải nhiệt nhân 1 + 1/COP thêm lần nữa vào lưu lượng đọc dạng LPM / m³/h của dàn.
9. **3 điểm của `HVACDUCTLINE` người dùng báo 10/12: ĐÃ LÀM XONG 10/12** (`docs/DUCTLINE_OFFSET_PLAN.md`, N1–N4): nhánh hai bên lệch nhau, nhãn chỉ
   ghi cỡ ống, ống mới nối tiếp ống cũ theo tâm. Kịch bản đạt trên cả hai CAD, `bin\Zw` đã build. Còn lại: thử tay T128–T130.
10. **3 điểm của `HVACDUCTLINE` người dùng báo 11/12: ĐÃ LÀM XONG 11/12** (`docs/DUCTLINE_SHOE_PLAN.md`, S1–S3): ống tròn vào trục vuông dùng chân rẽ,
   khổ ống chẵn trăm, các nét lệch nhẹ kéo về một đường tâm. Kịch bản đạt trên AutoCAD 2023 và ZWCAD 2026
   (`bin\Zw` đã build lại 11/12). Còn lại: thử tay T132–T134; dự án test `NormAcadTests` / `ZwNormTests` không build được từ 07/12 (cần tách phần ghi ống mềm).

11. **Dây điện chữ T / chữ thập (13–14/12): code xong, CHƯA gộp với máy `Admin`** (`docs/POWER_CROSS_PLAN.md`, W1–W3). Các commit `1616342`…`f13fc0c` chưa push (người dùng push). Máy `Admin` có code sửa 13/12 chưa push: làm theo mục 8 của plan (commit trên `Admin` trước, `git pull --no-rebase`, đánh số lại T nếu trùng T138/T139, chạy Pipe / Route / Bridge + Python bridge, tạo lại kết quả mong đợi `routedraft` / `bridge_routes` vì tuyến dây điện Corridor đã đổi, thêm kịch bản chữ thập, chạy hai CAD, chạy lại `hosts\setup-ai-hosts.ps1`). Build `bin\Zw` trên `Admin`. Thử tay T138–T139. Add-in AutoCAD trên máy `PC` đã build lại 00:35 14/12.

### 4.3 Trục đứng ống gió và ống nước: ĐÃ LÀM XONG 02/12

Phần dưới là bản nháp cũ ngày 01/12, giữ để tra cứu. Kế hoạch thật, câu trả lời của người dùng và tiến độ nằm ở
`docs/MEP_RISER_PLAN.md`. Tên block thật là `REC-UP` (gạch ngang), đặt gần X=4220615, Y=82149.

**Bối cảnh (câu trả lời 01/12).** Các lệnh vẽ ống gió / ống nước **không** vẽ trục đứng, chỉ vẽ mặt bằng: `HVACDUCTLINE` (kể cả chế
độ tính cỡ, tool `propose_ductline`), `HVACWATERSIZE` (`propose_water_sizes`), `HVACROUTEDRAFT` (`propose_routes`). Chỉ ống ga có
`HVACRISER`: mỗi tầng một hình tròn + nhãn, một bảng tổng hợp, trên layer `HVAC-RISER`, xdata `HVACAI_RISER`, chiều cao tầng giả định
3600 mm, không có tool cầu nối, chưa thử tay (T30).

**Yêu cầu của người dùng (01/12).** Lập kế hoạch trục đứng cho ống gió và ống nước, vẽ bằng block của `CAD/MEP_DWT_3.dwg` đặt quanh
X=4240858.1541, Y=164028.0554, Z=0.0001: trục ống gió là block `REC_UP`, kích thước là thuộc tính động; trục ống nước là block
`c-sec`, kích thước là đường kính hình tròn trong block.

**Đang bị chặn.** Template đã lưu (bản sao đổi sang DXF bằng AutoCAD 2021, giống bản trong git) **không có** `REC_UP` hay `c-sec` (đã
tìm mọi tên block và xdata `AcDbDynamicBlockTrueName`), và không có đối tượng nào trong khoảng 6 m quanh điểm trên.
`CAD\MEP_DWT_3.dwl` được ghi 01/12 20:37 bởi user `PC` khi `acad.exe` đang chạy: nhiều khả năng người dùng đã thêm hai block nhưng
chưa lưu. Cần: người dùng lưu template (hoặc chỉ ra file chứa hai block). Các script dò `insp*.py` nằm trong thư mục tạm của session
(có thể đã mất).

**Đề xuất** (tên lệnh tạm): `HVACMEPRISER` `[Duct/Water]`; Duct hỏi hệ SA / RA / EA / OA (preset vận tốc).
- Từng tầng, xa nhất trước (theo mẫu `HVACRISER`): bấm điểm trục hoặc `Shaft`. Nhu cầu của tầng: ống gió = `HVACAI_FLOW` của mạng đã
  vẽ gần điểm, không có thì tổng lưu lượng miệng gió (`TerminalReader`), không có nữa thì gõ CMH; ống nước = kW / LPM của FCU / AHU
  (`TerminalReader.ReadWater`), không có thì gõ kW. Tên tầng và chiều cao tầng (mặc định 3600, sửa được).
- Tính cỡ: trục là một `FlowTree` dạng chuỗi, `DuctSizer.SizeTree` / `WaterSizer.SizeTree` (cỡ không nhỏ đi về phía nguồn; preset,
  bảng ống thép DN15–DN600). Bảng trên dòng lệnh (cỡ, v, Pa/m, cảnh báo), preview + Yes/No, một nhóm Undo.
- Vẽ từng tầng: `REC_UP`, thuộc tính động đặt sau `AppendEntity` / `AddNewlyCreatedDBObject`; `c-sec` co theo đường kính ngoài lấy từ
  `WaterPipeTable`, hoặc nhân bản định nghĩa theo DN (tuỳ cấu trúc block); nhãn cỡ (ống gió trên `EIA_1 Airflow+velocity`, ống nước
  trên `EIA_1 PIPE ANNOTATIONS`), bảng tổng hợp trên `HVAC-RISER`; block ống nước đặt trên layer `EIA_1 <loại> DN<n>`. Xdata mới
  `HVACAI_MEPRISER` (không dùng lại bố cục `HVACAI_RISER`); chạy lại với cùng tên trục thì thay các đối tượng cũ.
- `HVACQTO` / `export_boq`: hiện `TakeoffReader` sẽ đếm block `REC_UP` / `c-sec` thành dòng thiết bị "Other". Kế hoạch: đổi các block
  trục có tag thành `ShaftPipeInput` (chiều dài = chiều dài đoạn) bằng một bộ chuyển nhỏ không phụ thuộc AutoCAD trong
  `HvacQuantityTakeoffCore.cs`, cộng vào bảng ống đứng gõ tay, log "N risers from the drawing".
- Cầu nối: tool `propose_risers` qua `HVACAIRUN` (người dùng bấm điểm trong CAD, preview + Yes/No); `cad_tagged kind=risers` liệt kê
  cả `HVACAI_MEPRISER`.
- File mới (cần duyệt): `MepRiserCore.cs`, `HvacMepRiser.cs`, `MepRiserWriter.cs`, `tests/OduRiserCoreTests/MepRiserTests.cs`, một probe
  headless cho P0. Sửa: `HvacQuantityTakeoff.cs`, `HvacQuantityTakeoffCore.cs`, `BridgeHandlers.cs`, `BridgeCore.cs`, `mcp_server.py`,
  `aitools/cad_tools.py`, `aitools/schemas.py`; kịch bản scripted `mepriser_duct`, `mepriser_water`, `bridge_mepriser`; tài liệu.
- AutoCAD + ZWCAD: cùng mã nguồn qua `ZwMap.targets`; đọc template vào `Database` phụ qua `TemplateSource` (tránh hộp "Missing SHX"
  của ZWCAD); `SetDatabaseDefaults`, xdata sau `AppendEntity`; suite ZWCAD trên máy `Admin` ở mốc.
- Giai đoạn: **P0** người dùng lưu template + probe headless thuộc tính động của `REC_UP` (tên, giá trị cho phép, điều khiển gì) và bán
  kính hình tròn của `c-sec` → ánh xạ DN; **P1** lõi + test; **P2** lệnh ống gió + kịch bản; **P3** ống nước (`c-sec`) + kịch bản; **P4**
  nạp vào `HVACQTO` / `export_boq`; **P5** tool cầu nối; **P6** tài liệu, thử tay T65–T68, lần chạy mốc.

**Câu hỏi cho người dùng (chưa trả lời):**
1. Lưu `MEP_DWT_3.dwg` có `REC_UP` và `c-sec`, hay cho biết file nào đang chứa chúng?
2. Chiều cao tầng: một chiều cao điển hình + sửa riêng từng tầng, hay gõ danh sách cao độ? Đoạn trên cùng và đoạn dưới cùng dài bao
   nhiêu?
3. Nhu cầu của tầng lấy từ đâu: mạng đã vẽ (`HVACAI_FLOW`), các đầu cuối được chọn, hay gõ tay?
4. Có vẽ thành cặp cấp + hồi (SA + RA, CHWS + CHWR) không, cách nhau bao nhiêu?
5. Hướng của `REC_UP`: cố định 0° hay theo một hướng bấm (vách hộp kỹ thuật)?
6. `c-sec`: hình tròn đúng đường kính ngoài thật, hay ký hiệu cỡ cố định + nhãn DN?
7. Nhãn cỡ trên mặt bằng từng tầng, bảng tổng hợp, hay cả hai?
8. Có ký hiệu lên / xuống (các tầng nằm dưới nguồn) không? Có nhiều trục trong cùng một hộp kỹ thuật không?
9. Có giữ một cạnh ống gió không đổi suốt trục (ví dụ cạnh áp vách) không?

## 5. Quyết định đã chốt với người dùng

**HVACQTO**
- Xuất `.xml` (SpreadsheetML). Ống thép `SCH40`. Hệ số dự phòng mặc định 1.0 ở ô F6
  sheet `DIEU HOA THONG GIO`. Thiết lập nhớ giá trị lần trước.
- Ống đồng nhận `a/b` và `RP a-b`, bỏ phần trong ngoặc. Thành ống đồng D12.7–D41.3 dày
  1.0 mm; không đề xuất lại 1.1 mm.
- `CWS`/`CWR` là ống thép. Phụ kiện ống gió có xdata `HVACAI_FITTING` không được bóc.
- 01/12 (người dùng báo lỗi, sửa ở `47f1524`): dòng ống đứng trong dialog phải xoá được (chọn dòng + Delete, nút "Xóa dòng",
  "Không có ống đứng"); bảng trống được lưu (không còn dòng `shaft=` trong `HVACQTO.settings`), nên lần sau mở ra trống.

**Ống gió**
- Phụ kiện là polyline, không bóc khối lượng. Co chữ nhật R tâm = 0.75W.
- Côn: L = max(W_lớn/2, 1.207·ΔW, 1.207·ΔH); côn lệch tâm L = max(W_lớn/2, 1.732·ΔW).
- Chân rẽ: vát 45°, L = max(Wb/2, 102 mm), miệng Wb + L.
- HVACDUCT: chiều dài bằng click hoặc Enter dùng chiều dài trong hộp thoại.
- HVACDUCTALIGN: hai ống song song thì nối luôn, gộp một block; nhánh vuông góc tự thêm
  chân rẽ. HVACSTRETCH: block nằm trọn trong vùng quét thì dời nguyên khối.

**Ống nước, ống ga, dây**
- Bộ chia ga `Branch Connection (1)`, tỉ lệ 1.24, cắt ống ở 3 cổng, layer RP phía vào.
- Quy tắc ống ga: hai bộ chia cách nhau ≥ 1000 mm; từ đầu ra bộ chia tới chỗ gấp ≥ 500 mm
  thẳng; bộ chia đầu tới dàn xa nhất ≤ 40 m, cảnh báo > 37 m.
- Sizing ống ga theo Daikin VRV IV (kW = index × 0.112); nhãn `%%C15.9/9.5`.
- HVACDRAIN: nhỏ nhất D27, nhánh 45° dài 300 mm. HVACPOWERWIRE: móc 45° 300 × 300.
  HVACCTRLWIRE: mỗi dàn một polyline, cách nhau k × 150 mm.

**Tầng 0 và chuỗi phòng → máy → tuyến (21–22/11)**
- Làm tầng 0 trước MCP. Sau khi thấy heuristic tự động không ổn trên bản vẽ thật, chọn
  hướng **bán tự động** (người dùng chọn vùng và tick layer tường trong AutoCAD).
  **Không dùng TraceBoundary.**
- Lõi tìm phòng: polygonize, thay cung cửa bằng dây cung, bịt ô mở giữa hai đầu tường
  ≤ 1800 mm, nối khe ≤ 50 mm, bỏ mặt hẹp < 400 mm. Không dùng máy học cho hình học.
- **Hộp kỹ thuật nhận theo chữ X** (hai nét chéo cắt nhau ở giữa) hoặc chữ HKT/gen/shaft;
  vùng quét cánh cửa không được tính là trục kỹ thuật.
- Layer kết quả: `HVAC-ROOM`, `HVAC-ROOM-TEXT`; nét `HVAC-ROOM-SPLIT` luôn là tường.
- Tải lạnh: **diện tích × W/m² theo loại phòng × hệ số dự phòng**; bảng W/m² do người dùng
  cung cấp. Làm cả 3 tầng (tải, đặt máy, tuyến thô); không thêm cassette 2,2/8,0 kW.
- Máy `PC` build và thử trên AutoCAD 2021 (máy này không có 2023; chốt lại 29/11).

**Phần AI (22–23/11)**
- Ưu tiên phần AI. Làm theo `docs/AI_MCP_PLAN.md`: Phase 1 rồi Phase 2.
- Host: **VS Code + GitHub Copilot Free** (`.vscode/mcp.json`).
- Bộ đánh giá: **5 bản vẽ trong `CAD/`**.
- Nguyên tắc: AI không chạy trong AutoCAD, không nhận file DWG, mọi thao tác ghi phải qua
  preview và Yes/No, không có tool chạy lệnh tuỳ ý.
- Chế độ bảo mật `normal` / `redact` / `numbers_only`; mức trong cấu hình là mức tối thiểu.
- **29/11:** duyệt và làm đợt chỉnh MCP server (A5). Phase 2 phải có kế hoạch chi tiết trước
  (A6, `docs/PHASE2_PLAN.md`). `HVACNORM`, `HVACDUCTLINE`, `HVACQTO` thành tool cho host theo
  **cách B** (cầu nối Phase 2, bản vẽ đang mở), không làm `process_drawing` headless (A7).
- **29/11, kế hoạch Phase 2 đã duyệt** (mục 8 của `docs/PHASE2_PLAN.md`):
  - làm lần lượt: MVP (cầu nối + `propose_norm`, `propose_ductline`, `export_boq`) trước, rồi
    phòng → tải → dàn lạnh → tuyến;
  - cầu nối bật bằng tay với `HVACAIBRIDGE`; `autostart` là tuỳ chọn, mặc định tắt;
  - `export_boq` hiện hộp Save trong CAD **mỗi lần**; Cancel trả `cancelled` cho AI;
  - chưa chọn gì thì tool **từ chối** (`nothing_selected`), AI nhắc người dùng chọn trước; cầu
    nối không bao giờ hỏi chọn trong CAD;
  - thiết lập AI truyền vào **không** được lưu thành giá trị nhớ của dialog.
- **30/11:** làm bước 6 (phòng → tải → dàn lạnh → tuyến) **trước** khi thử tay MVP, đảo thứ tự
  "thử tay MVP rồi mới làm bước 6–7" của kế hoạch.
- **30/11:** người dùng xoá server `hvac-cad` khỏi `.vscode/mcp.json` (`97a8807`) **có chủ ý**: thư mục repo là `AI_CAD`
  trên cả hai máy, server MCP của Claude Code lấy từ `.mcp.json`. Không thêm lại mục này, không đề nghị thêm lại (lần
  thêm lại nhầm `5c701e2` đã hoàn tác ở `42b18b7`).

**Chuẩn hoá ống, ống gió và lập lại BOQ (23/11)**
- **Ít tool:**
  - Phía host chỉ có `mep_map`.
  - Phía AutoCAD có hai lệnh `HVACNORM` và `HVACDUCTLINE`.
  - BOQ vẫn lập bằng `HVACQTO` (mở rộng), không thêm tool BOQ riêng.
- **AI nhận diện layer:** AI nhận diện layer của tư vấn khác và đưa về chuẩn template. Kích thước còn thiếu được đoán từ chữ gần ống.
- **Không tạo layer mới:**
  - Ống có vật liệu trùng BOQ (CHW thép, nước ngưng uPVC, ống ga đồng) chuyển sang layer `EIA_1` **có sẵn**, nạp từ template nếu bản vẽ chưa có.
  - Ống vật liệu khác giữ layer cũ. Trong BOQ, dòng của nó có **tiền tố** = mã hệ trong nhãn (hoặc tên layer cũ), dạng `WS - Ống PPR PN10 D90`.
  - Tên hạng mục theo vật liệu do Claude đề xuất (người dùng giao "đề xuất thêm").
- Màu, kiểu nét hoặc độ dày nét bị ghi đè (HIDDEN, màu riêng) là **lỗi ghi đè**, được đưa về ByLayer.
- Chiều cao ống đứng: **người dùng nhập** trong hộp thoại ống đứng của `HVACQTO`.
- Ống gió: đọc ống gió nét đơn, và có lệnh vẽ ống gió từ nét đơn giống `HVACREFRIG`/`HVACDRAIN`.

**Tính cỡ ống và cửa sổ duyệt (`docs/SIZING_REVIEW_PLAN.md`, duyệt 30/11)**
- Người dùng duyệt mọi đề xuất của bản nháp, chỉnh Q2, Q3, Q6 và thêm Q17. Bảng đầy đủ ở mục 9 của kế hoạch.
- Ống gió (Q1, Q2, Q4, Q7): equal friction 0,8 Pa/m (cấp, gió tươi), 0,65 (hồi, hút); trần vận tốc chính 7,
  nhánh 5, nhánh cuối 3 m/s; bước cỡ 50 mm đến 1000, 100 mm trên đó, nhỏ nhất 150. **Tỷ lệ cạnh ≤ 4 không phải
  quy tắc cứng**: chiều cao tối đa (trần thấp, nhập theo dự án) ưu tiên hơn, vượt tỷ lệ chỉ cảnh báo. Lưu lượng
  tính bằng m³/h, nhãn `500x400 / 3600 CMH`. Tính cỡ nằm ở `HVACDUCTLINE`, không ở `HVACDUCT`.
- Lưu lượng miệng gió (Q3): chữ trong block / tên block → chữ gần đầu lá → nhập tay. **Không thêm catalogue
  Daikin**; người dùng không có bảng lưu lượng theo model.
- Ống nước (Q5, Q6, Q8): lệnh mới `HVACWATERSIZE`; ΔT lạnh 5 K, giải nhiệt 5 K (32/37 °C), COP 5,0. **Theo
  ASHRAE**: ≤ DN50 chỉ giới hạn v ≤ 1,2 m/s; > DN50 ≤ 400 Pa/m và v ≤ 3 m/s; nhỏ nhất DN20. **01/12: bảng ống thép của
  người dùng thay Schedule 40** (`D:\Tài liệu\Bảng tính\1.Độ dày ống thép.xlsx`, sheet "Thép hàn": ID = đường kính ngoài cột C
  − 2 × độ dày cột D "mạ", người dùng chọn cột D; DN15–DN600, vượt DN600 là `NoFit`; DN700–1000 bỏ vì chưa có độ dày; `4c7f3f1`).
- Q17 (người dùng thêm): thông gió sự cố, ống chính tối đa 20 m/s, nhánh 15 m/s; hút khí thải dây chuyền 10 m/s.
  Là preset vận tốc chọn cho từng mạng. Ánh xạ `SE` → sự cố, `PE` → dây chuyền: **người dùng xác nhận 01/12** (Q20).
- Cửa sổ duyệt (Q9–Q15): PaletteSet, form không modal dự phòng; layer nháp `HVAC-ROOM-DRAFT`; `HVACROOMS` mặc
  định duyệt bằng palette, "Quick" là tuỳ chọn; tải + dàn lạnh chung một palette, lệnh mới `HVACLOADUNITS`; cầu
  nối mặc định `review_open`, `review: false` giữ Yes/No. Thứ tự: P0 → C1 → C2 → D1, rồi A và B (A1 song song được).
- Q16: có trường `w_per_m2_override` theo phòng.
- Người dùng cho làm C1 ngay sau P0 ("đồng ý ... làm tiếp C1"), rồi C2.
- 30/11, sau C3 ("đồng ý đề xuất", Q18–Q19 ở mục 9 của kế hoạch, làm trên máy `PC`, commit `a0b7160`):
  - Q18: "Recompute from walls" mang id + tên của dòng **chỉ đổi tên** sang đúng một phòng tìm lại chứa điểm trong của nó (cách
    mọi đường bao tìm lại ít nhất 100 mm); không được thì giữ dòng + cờ "name not carried". Dòng đổi loại, đổi hình vẫn được giữ.
  - Q19: cờ "overlaps room <id>" ở **cả hai** dòng chồng nhau trên 0,5 m² và trên 2 % dòng nhỏ hơn.
- 01/12 (Q20): `SE` = thông gió sự cố, `PE` = hút khí thải dây chuyền (xác nhận); cảnh báo của cửa sổ duyệt chuyển sang tiếng
  Việt (đã làm, `ecb6b72`); chấp nhận các ngưỡng cờ hiện tại và các lựa chọn mở của C1–C3 như đề xuất.
- 01/12, phase E (Q7): **không** tính hay gợi ý cỡ trong `HVACDUCT` ("không tính kích thước"); E chỉ gồm cầu nối cho A/B và
  lệnh chỉ đọc `HVACDUCTCHECK`. Tool tính cỡ chỉ mở bảng trong CAD, người dùng quyết định cỡ (không có chế độ "AI chọn cỡ").

**Trục đứng ống gió / ống nước (yêu cầu 01/12; kế hoạch nháp chưa duyệt, mục 4.3)**
- Vẽ bằng block của template `CAD/MEP_DWT_3.dwg`: trục ống gió là `REC_UP` (kích thước là thuộc tính động), trục ống nước là `c-sec`
  (kích thước là đường kính hình tròn trong block). Các lựa chọn khác chờ người dùng trả lời 9 câu hỏi ở mục 4.3.

**Usage và test (người dùng chốt 01/12)**
- Để giảm usage: mỗi giai đoạn chỉ chạy bộ test liên quan tới phần đã đổi; chạy đủ (`run-zw-tests.ps1 -Suite all`, cả hai CAD,
  so dump `-ZwDump`) chỉ ở mốc (cuối D2, cuối A, cuối B; đã chạy). Sửa lỗi thì chỉ chạy lại bộ hỏng.
- Mỗi giai đoạn chỉ cập nhật tài liệu ở hai chỗ: tiến độ trong kế hoạch của nó (mục 10 của `SIZING_REVIEW_PLAN.md`) và một dòng
  trong `CLAUDE.md` (thêm `docs/MANUAL_TESTS.md` khi có việc thử tay mới). Chi tiết vào `docs/COMMANDS.md` / `docs/TESTING.md`.
- `CLAUDE.md` giữ gọn (rút gọn ở `b46186e`); mô tả lệnh ở `docs/COMMANDS.md`, test, sự thật ZWCAD, lỗi dễ vấp ở `docs/TESTING.md`.

**AutoCAD và ZWCAD (28/11)**
- **Từ 28/11, mọi kế hoạch xây dựng hay sửa lệnh phải khả thi cho cả AutoCAD và ZWCAD
  2026.** Mỗi kế hoạch có một mục riêng cho hai phần mềm: API cần dùng và ZWCAD có không,
  khác biệt đã biết, cách test trên từng bên, shim `#if ZWCAD` nếu cần. Build cả hai bản
  trước khi báo xong.
- Một mã nguồn: `cad_addin/src` viết cho AutoCAD; bản ZWCAD đổi namespace lúc build. Chỉ
  dùng shim `#if ZWCAD` cho chỗ khác biệt thật.
- Test trên ZWCAD được mở một phiên ZWCAD riêng (cùng profile của người dùng), không đụng
  phiên đang mở, chỉ tắt đúng PID của mình. Không đổi cài đặt bảo mật hay biến hệ thống
  lâu dài (`OSMODE` tắt tạm trong script rồi trả lại).
- Được tạo khoá `HKCU\...\ZWSOFT\ZWCAD\2026\en-US\Applications\HvacAiCadAddin` (đã tạo).
  Gỡ bằng `register-zwcad.ps1 -Unregister` trước khi chạy `run-zw-tests.ps1`, nếu không
  add-in bị nạp hai lần.
- Được thêm chế độ test bỏ qua dialog (`HVACAI_TEST=1`).
- Claude commit, người dùng tự push (xem "Git và cách làm việc").

**Git và cách làm việc**
- **Quy tắc hiện hành (người dùng chốt 28/11, áp dụng cho mọi máy): Claude commit, người dùng
  tự push.** Claude commit việc đã xong lên `main` (commit gọn, chỉ đưa đúng các file của việc
  đó, kèm dòng Co-Authored-By), không bao giờ push, kể cả tag.
  - Lịch sử: từ 23/11 đến 28/11 người dùng tự làm mọi việc commit, push, gộp nhánh (Claude chỉ
    báo file đã đổi); trước đó Claude commit trên `hvac-room-chain`. Quy tắc 23/11 không còn
    hiệu lực.
- Không thêm bản vẽ của khách hàng mới vào git. Các bản vẽ đang có trong `CAD/` (đã nằm trong git
  từ commit đầu) **được giữ trong git** (người dùng chốt 29/11, mục 4.1.9).
- **Thư mục repo là `C:\Users\Admin\AI_CAD`** (người dùng chốt 29/11; đảo lại quyết định 28/11
  đổi tên thành `hvac_ai`). Sửa đường dẫn trong code ở chỗ cần; ưu tiên đường dẫn tương đối
  (`$(MSBuildThisFileDirectory)`, `${workspaceFolder}`, `$PSScriptRoot`, `Path(__file__)`).
  Chỉ `.mcp.json`, `start.scr`, `start_zw.scr` còn đường dẫn tuyệt đối (mục 1).
- **Giao việc cho agent con để tiết kiệm context** (người dùng yêu cầu 28/11, áp dụng từ 29/11):
  sửa code, lập kế hoạch và đọc file lớn (file này, `docs/AI_MCP_PLAN.md`, `docs/PHASE2_PLAN.md`,
  mã nguồn lớn) đều giao agent con, kèm đủ ràng buộc (quy tắc git, bản vẽ `CAD/` chỉ đọc, duyệt
  kế hoạch trước thay đổi lớn, kế hoạch cho hai CAD). Session chính chỉ giữ kết luận, báo lại
  bằng tiếng Việt. Kế hoạch cho thay đổi lớn vẫn phải được duyệt. Agent chạy tuần tự; chỉ chạy
  song song khi người dùng yêu cầu.
- **Thử tay để dồn một đợt** (29/11): người dùng chưa thử tay gì từ khi xong `HVACPIPESIZE` và
  không muốn buổi thử bán tự động. Claude không nhắc thử tay sau từng bước, thêm việc thử tay mới
  vào `docs/MANUAL_TESTS.md`, và báo trạng thái là "chưa thử tay" cho tới khi người dùng báo kết quả.
- Sửa trực tiếp trong thư mục chính. Không đụng AutoCAD hay Excel đang mở; `MEP_DWT_3.dwg`
  và các bản vẽ trong `CAD/` chỉ đọc, chỉ xử lý trên bản sao.
- Trả lời bằng tiếng Việt; tên định danh, commit message, comment code bằng tiếng Anh.
- **Kế hoạch có mục "AI host"** (03/12): mọi kế hoạch tính năng nói rõ AI host điều khiển nó thế nào. Ưu tiên thêm tham số
  vào tool có sẵn liên quan thay vì tạo tool mới (người dùng chọn gộp `pick_ports` vào `propose_routes`).

**Duyệt phòng mở lại (05/12, `docs/REVIEW_REOPEN_PLAN.md`)**
- Giữ hai lớp: `HVAC-ROOM` (đã chốt) và `HVAC-ROOM-DRAFT` (đang duyệt); không gộp một lớp.
- Mở lại TẠI CHỖ trên chính polyline (giữ handle, `HVACAI_ROOM`, `HVACAI_LOAD`), không tạo polyline mới.
- Biên dạng đổi: tính lại kW, chỉ cảnh báo về máy trong phòng, không tự sửa máy. Có làm phần AI host (V4).
- `HVACLOADUNITS`: phòng đã có `HVACAI_LOAD` thì lấy loại phòng và W/m² từ đó ("khi commit thì có xdata rồi").

**Hướng quay hàng máy (06/12, `docs/UNIT_FACING_PLAN.md`)**
- Làm cả `face` và `back`; chỉ cho máy giấu trần và cassette; không cần đổi hướng từng máy riêng.
- Một khe chung `gap_across_mm` (bỏ `gap_rear_mm`), mặc định 3000 mm khi quay. Máy giấu trần đo từ mép cửa gió (quy tắc 05/12),
  không có cửa gió phía sau thì lấy cửa gió cấp gần nhất; cassette đo từ thân máy (đuôi / đầu), với tường cũng vậy.
- Block cassette: ống nối ở điểm chèn của block (người dùng đã đổi trong template 06/12).

**Cửa gió cụm máy giấu trần (05/12–06/12)**
- Cửa gió ở đầu ống mềm chỉ dời dọc trục gió, không lệch ngang; cửa gió cấp cách đều máy, cửa gió hồi cách đều máy.

**Thứ tự phòng và mã theo tầng (06/12, `docs/ROOM_ORDER_PLAN.md`)**
- Gom tầng theo khoảng cách 4000 mm; có tùy chọn khung tầng `HVAC-FLOOR` khi các tầng đặt sát hơn.
- Mã dạng `101` (tầng + 2 chữ số) cho ít ký tự; Commit đánh lại mã theo tầng (kể cả phòng mở lại).

**Cách làm với agent (05/12)**
- Người dùng thấy agent Sonnet gây nhiều lỗi: C# ghi xdata / Commit / Cancel / undo / luồng lệnh giao Opus; Sonnet chỉ việc máy móc
  (tài liệu, test theo mẫu có sẵn, đổi tên). Sau mỗi agent, review diff ở luồng chính trước khi báo xong. Brief có checklist.
- Không mở agent Plan tìm tự do (tốn usage): tìm bằng Grep giới hạn ở luồng chính trước; brief agent liệt kê đúng file / dòng được đọc.

**HVACDUCTLINE (07/12, `docs/DUCTLINE_FIX_PLAN.md` mục 3)**
- Cửa gió giữa đoạn nhận theo tên block như phần đặt dàn lạnh (`IsDiffuserName`: diffuser / linear / grill), không bắt buộc layer, trong 400 mm.
- Không lọc miệng gió hồi / thải dưới ống cấp (chấp nhận rủi ro; sửa dòng trong bảng sizing). Côn thu cách chân rẽ / cửa gió 50 mm.
- Ống mềm tới cửa gió: mọi đầu cuối, dài cố định L (1500), đường kính theo lưu lượng (cột Flex D) hoặc hộp thoại (250), không vẽ phụ kiện chỗ nối.

**HVACLOADUNITS (07/12)**: sửa nhiều dòng chỉ ở `HVACLOADUNITS` (không ở `HVACREVIEW`); bấm chuột vào dòng đã chọn giữ nhóm; không thêm `HVACREVIEWDO` / `HVACREVIEWTEST` vào bảng lệnh của `CLAUDE.md`.

**Dây điện (13–14/12, `docs/POWER_CROSS_PLAN.md` mục 3)**
- Chữ T cuối trục: dàn bên phải chiều đi của trục nối bằng móc ngược, dây đi thẳng sang dàn kia và kết thúc tuyến; thiếu chỗ thì nhánh thả có cảnh báo.
- Hai dàn đối diện lệch nhau ≤ 300 mm (ô trong hộp thoại, 0 = chỉ thẳng hàng): chữ thập tại điểm giữa, hai nhánh thẳng, đầu dây dừng trong thân dàn (không gấp về điểm chèn), ở mọi chế độ nháp; ống ga / nước ngưng không đổi.

## 6. Memory của Claude (để tạo lại trên máy mới)

Memory hiện có trên máy `PC` (thư mục ở mục 1):
1. **machine-pc-environment** (project): máy `PC` có AutoCAD 2021/2024, Python 3.12 + venv
   trong repo, quyền ghi cấp bằng icacls, add-in build được với 2021 và chạy ngầm ổn.
2. **tang0-arch-survey** (project): kết quả khảo sát 5 bản vẽ, các quyết định tầng 0, chuỗi
   lệnh đã làm, các giả định cần hỏi lại (cổng cassette, bảng W/m²).
3. **ai-mcp-integration** (project): đề xuất MCP 21/11, kế hoạch 4 phase, host VS Code +
   Copilot Free, Phase 1 xong, Phase 2 xong cả 7 bước (21 tool MCP; bước 7 trên máy `Admin` 30/11),
   `SIZING_REVIEW_PLAN` xong hết P0–E 01/12 (23 tool MCP); đang chờ quyết định khung chat và Claude API (Phase 3). (Dòng mục lục
   memory trên máy `PC` còn ghi "D1 interrupted 01/12 (uncommitted WIP)": đã cũ, sửa thành "SIZING_REVIEW P0-E done 01/12, 23 tools".)
3c. **Chính sách usage/test 01/12** nằm trong `CLAUDE.md` ("Usage and test policy"), không cần memory riêng.
3a. **delegate-to-agents** (feedback, 28/11): sửa code, lập kế hoạch, đọc file lớn giao agent
   con để tiết kiệm context; truyền đủ ràng buộc; vẫn chờ duyệt kế hoạch (mục 5).
3b. **manual-tests-pending** (project, 29/11): người dùng chưa thử tay gì từ khi xong
   `HVACPIPESIZE`; mọi việc thử tay ở `docs/MANUAL_TESTS.md`; không nhắc thử tay sau từng bước.

4a. **git-user-handles-commits** (feedback, sửa 28/11): Claude commit lên `main`, người
   dùng tự push; Claude không push.
4b. **pipe-audit-boq-tool** (project, 23–24/11): yêu cầu kiểm tra ống theo quy tắc add-in và
   lập lại BOQ; vị trí bộ bản vẽ thầu; các quyết định ở mục 5; kết quả khảo sát ở mục 7.6;
   trạng thái 3 bước (đều xong và đã commit, chờ thử tay).

Memory từ máy cũ, tạo lại nếu cần:
4. **main-session-delegation** (feedback): session chính điều phối, được tự tạo agent con;
   kế hoạch thay đổi lớn vẫn cần duyệt; trả lời bằng tiếng Việt.
5. **duct-fittings-are-polylines** (project): phụ kiện ống gió là polyline, HVACQTO không bóc.
6. **edit-location** (feedback): sửa trong thư mục chính; gộp việc ở worktree về thư mục chính.
7. **hvac-draw-commands-decisions** (project): quyết định 18–19/11 cho ống gió, ống ga, S1–S4.
8. **sizing-and-wire-commands** (project): quyết định 20/11 cho sizing và dây.

Memory mới trên máy `Admin` (28/11; máy `PC` cũng đã có), tạo lại trên máy khác:
9. **zwcad-port** (project): ZWCAD 2026 Professional ở `D:\ZWCAD`; cách build hai bản;
   các bước 1–4 đã xong và kết quả test; lỗi `SendStringToExecute` chỉ khi chạy bằng
   script; khoá tự nạp đã tạo; người dùng tự push.
10. **plan-for-autocad-and-zwcad** (feedback): mọi kế hoạch phải khả thi và được test trên
    cả AutoCAD và ZWCAD (mục 5).

Memory mới trên máy `Admin` (01–02/12), tạo lại trên máy khác:
11. **usage-saving-policy** (feedback, 01/12; thêm 02/12): CLAUDE.md gọn; mỗi bước chỉ chạy test liên quan; chạy đủ chỉ ở mốc; tài liệu
    ở 2 chỗ. Từ 02/12 bỏ hẳn bước so sánh `-ZwDump`.
12. **reuse-existing-code** (feedback, 02/12): tận dụng tối đa code và công cụ có sẵn; ghi rõ trong mọi lời giao việc cho agent.
13. **mep-riser-plan** (project, 02/12): câu trả lời về trục đứng, thông số `REC-UP` / `c-sec`, R1–R4 xong.
14. **unit-families-request** (project, 02–03/12): câu trả lời về các loại máy, thông số block, U1–U6 xong.
15. **sizing-review-plan** (project, 30/11–02/12): quyết định và tiến độ của `SIZING_REVIEW_PLAN` (xong hết).
16. **ai-hosts-request** (project, 03/12): host Claude Code + Codex, thư mục `C:\Users\Admin\HVAC_AI_HOST`, H1–H3 xong.
17. **zwcad-aliases-from-autocad** (project, 30/11): alias `acad.pgp` đã gộp vào `ZWCAD.pgp` (có bản sao lưu); bản sao cả hai ở `cad_config\`.
19. **ai-edit-flex-plan** (project, 04/12): câu trả lời và tiến độ của `docs/AI_EDIT_FLEX_PLAN.md` (P1, P2 xong; P3, P4 còn; một lần chạy đủ cuối P4).
20. **usage-saving-policy** (mục 11) thêm 04/12: tới khi reset usage tuần chỉ chạy test lõi + Python mỗi bước; tài liệu đúng 2 chỗ; giao tiếp agent đang có thay vì mở agent mới.
21. **usage-saving-agents** (feedback, 04/12; thêm 05/12): việc nhỏ giao agent Sonnet mới với brief hẹp; quy tắc 6 (Grep giới hạn trước,
    brief liệt kê file / dòng) và 7 (Opus cho C# xdata / Commit / Cancel / undo / luồng lệnh, review diff mọi agent).
22. **unit-spacing-plan** (project, 05/12): S0–S7 xong, S8 + S9 trên máy `Admin`; máy giấu trần không có khoảng cách tường mặc định.

Memory mới trên máy `PC` (03/12), tạo lại trên máy khác:
18. **plan-for-ai-host** (feedback, 03/12): mọi kế hoạch tính năng có mục "AI host": tool MCP / bridge nào điều khiển (mới hay thêm
    tham số vào tool có sẵn; người dùng thích gộp vào tool có sẵn), người dùng làm gì trong CAD, test Python + bridge.

Memory cập nhật trên máy `PC` (07/12 – 14/12), tạo lại trên máy khác:
23. **delegate-to-agents** (feedback) thêm 07/12: luồng chính là người điều phối (nhận lệnh, giao agent, xem lại diff, commit, báo cáo); chỉ tự làm tra cứu nhỏ.
24. **admin-unpushed-1312** (project, 14/12): máy `Admin` có code 13/12 chưa push; gộp với W1–W3 của máy `PC` theo mục 8 `docs/POWER_CROSS_PLAN.md` trước khi làm trên `Admin`.

## 7. Kết quả nghiên cứu và đề xuất

### 7.1 Nghiên cứu AI cũ (14/11 và 20/11, theo agent research)
- AI của Autodesk (Assistant, MCP server) chỉ có từ AutoCAD 2027 và gần như chỉ đọc.
- Kiến trúc: Python ngoài AutoCAD, AI chỉ đề xuất, người dùng duyệt, mỗi lần áp dụng là
  một nhóm Undo. Đọc bản vẽ bằng hình học trước; LLM chỉ lo ngữ nghĩa và xếp hạng.
- Gemini API miễn phí thì dữ liệu bị dùng để huấn luyện; Gemini CLI ngừng cho tài khoản cá
  nhân từ 18/06/2026. GitHub Models đóng từ 30/07/2026.

### 7.2 Khảo sát 5 bản vẽ (21/11)
- `P-KT`: kiến trúc thuần, khoảng 20 mặt bằng trong model space, **chữ TCVN3**, tường nằm
  cả trên layer nét (`Net cat`, `A-Netthay`), một đường cắt nét `HIDDEN` xuyên mọi mặt
  bằng, cột tờ cũ bị gạch chéo; nhãn `DT. x M2` là diện tích cả căn hộ/phòng khách sạn.
- `Nhà chống rung`: bộ nhiều tờ, Unicode Việt–Trung, layer chuẩn `CJSC.*`.
- `17.1 LK-E9`, `C1-DHTG`, `D1-DHTG`: bản vẽ MEP, kiến trúc là xref đã bind lồng nhiều lớp
  (D1 khoảng 800 000 đối tượng); C1 phải chạy `AUDIT` trước `DXFOUT`.
- Kết luận: tên layer khác nhau theo từng văn phòng, heuristic tự động hỏng khi đổi bản
  vẽ, nên chọn hướng bán tự động.

### 7.3 Nghiên cứu cách tìm phòng (21/11, agent research, phần lớn là suy luận)
- TraceBoundary của AutoCAD: rẻ nhưng hỏng khi tường hở (người dùng không chọn).
- Polygonize + bịt cửa có chủ đích: làm lõi (đã làm).
- Máy học (FloorPlanCAD, CADTransformer…): bộ dữ liệu FloorPlanCAD giấy phép CC BY-NC,
  không cho đa giác chính xác, cần GPU: không làm.
- AI nhìn ảnh: chỉ hợp để đặt tên/phân loại phòng và gợi ý layer.

### 7.4 Host, giá và bảo mật (22/11, theo claude.com/pricing và tài liệu Claude Code)
| Host | Giá | Ghi chú |
| --- | --- | --- |
| Claude Desktop / Claude Code | Pro $20/tháng ($17 trả năm), Max $100, Ultra $200 | MCP tốt nhất; gói cá nhân phải tắt huấn luyện |
| Claude Team | $25/người/tháng ($20 trả năm), tối thiểu 2 | Không huấn luyện, lưu 30 ngày |
| Claude Enterprise | $20/ghế (năm) + phí API, tối thiểu 20 | Tự đặt thời gian lưu, ZDR nếu được duyệt |
| Claude API | Opus 5.5 $4/$20, Sonnet 5.5 $2/$10, Haiku 5.5 $0,10/$0,50 mỗi 1M token | Ước tính soát một tầng ≈ $0,05 (Sonnet) |
| VS Code + Copilot | Free, Pro $10, Pro+ $39 | **Đã chọn Free**; giới hạn lượt dùng, có thể không đọc ảnh |
| LM Studio (offline) | Miễn phí | Máy `PC` chỉ có GTX 1660 SUPER 6 GB, 16 GB RAM: không đủ; cần khoảng 24 GB VRAM |

- Bảo mật theo 5 mức: tắt huấn luyện (gói cá nhân, lưu 30 ngày) → gói thương mại
  (Team/Enterprise/API) → chạy qua đám mây riêng (Bedrock, Google Cloud, Foundry) →
  **gửi tối thiểu** (đã làm trong Phase 1: chế độ `redact` và `numbers_only`) → offline.
  Đề xuất: Team + gửi tối thiểu; dự án mật dùng `numbers_only`.
- **Khung chat trong AutoCAD** (đề xuất 23/11, chờ quyết định): lệnh `HVACAI` mở khung dock
  (lịch sử chat, ô prompt, chế độ bảo mật, chọn model, chi phí); `ai_agent.py` chạy ngoài
  AutoCAD, gọi Claude API với các tool Phase 1 và Phase 2; đề xuất có nút Xem preview /
  Áp dụng / Bỏ; API key trong Windows Credential Manager; giới hạn chi phí. Ước tính
  Sonnet 5.5: $0,05–0,12 mỗi yêu cầu, $25–50/tháng cho 20 yêu cầu/ngày.

### 7.5 Review repo CAD-MCP (github.com/daobataotie/CAD-MCP, MIT, 23/11)
- Server MCP (mcp 1.x, FastMCP) không gắn host; dùng với Claude Desktop, Cursor, Windsurf,
  TRAE, hoặc HTTP. Điều khiển AutoCAD/GstarCAD/ZWCAD đang mở **qua COM** (`win32com`),
  35 tool vẽ/sửa/truy vấn, `send_command` chạy lệnh tuỳ ý.
- **Nên học:** đọc bản vẽ đang mở qua COM (cho Phase 2, chỉ đọc); luồng COM riêng, tự thử
  lại khi AutoCAD bận (`RPC_E_CALL_REJECTED`), nhóm Undo; đánh dấu tool chỉ đọc/phá huỷ;
  báo tiến độ; đầu ra có cấu trúc; prompt mẫu; kiểm tra server bị chạy sai cách.
- **Không học:** `send_command` và các tool ghi không preview; tool vẽ hình cơ bản; bộ
  phân tích câu lệnh bằng regex; đọc cả bản vẽ lớn qua COM (quá chậm).
- **Dò AutoCAD trong registry:** CAD-MCP liệt kê `HKCR\AutoCAD.Application.xx` rồi chọn bản
  mới nhất. Trên máy `PC` khoá này có cả 24.1 và 24.2 dù không cài 2022/2023 (đăng ký sót),
  nên dễ nối nhầm. Khoá đúng cho thư mục cài là
  `HKLM\SOFTWARE\Autodesk\AutoCAD\R24.x\ACAD-xxxx:409\AcadLocation` (máy `PC`: R24.0 =
  2021, R24.3 = 2024). Đề xuất: dùng khoá này cho `accoreconsole` trong `aitools`; ở
  Phase 2 chỉ nối với phiên AutoCAD đang chạy thật; bỏ qua R25+ (AutoCAD 2025+ dùng
  .NET 8); không áp dụng cho `AcadDir.props`.

### 7.6 Bộ bản vẽ thầu cơ điện (23–24/11)

Thư mục ở mục 1. Bộ này của tư vấn khác: chuẩn layer `M-P-*`, `M-HVAC-*`, `0-M-*`; mặt
bằng nằm trong xref.

**M-1-01 đến M-1-11 (cấp thoát nước, bếp)**

| Bản vẽ | Nội dung | Kết quả (tính cả mức đoán) |
| --- | --- | --- |
| M-1-01, M-1-02 | Sơ đồ nguyên lý (tên tờ trong paper space) | Tool cảnh báo, không tính BOQ |
| M-1-03~06 | Mặt bằng cấp nước | 99% chiều dài có kích thước |
| M-1-07~10 | Mặt bằng thoát nước | 85% chiều dài có kích thước |
| M-1-11 | Thiết bị bếp | Gần như không có ống |

- Kích thước chỉ nằm trong chữ (`WS-PPR-DN90`, `WW-UPVC-DN110, I=1%`). Chữ cao 600 mm, hệ
  số độ rộng 0,75, đặt ngay sau đầu ống, nên phải đo khoảng cách từ **khung chữ** chứ không
  từ tâm chữ.
- Lỗi tìm được ở mặt bằng thoát nước:
  - 59 SPLINE, khoảng 51 m;
  - 45 m nét vẽ hai lần;
  - 111 nét ghi đè kiểu nét HIDDEN;
  - các khe hở 10–150 mm.
- Mỗi layout có một dải chú giải layer, mỗi layer một nét 3 m. Khung tên vẽ trên layer `0`
  trong model space.

**M-4-10~11 (ống gió AHU) và M-4-12~14 (thông gió)**
- Ống gió vẽ **nét đơn** (đường tâm) trên `M-HVAC-DUCT-SA/RA/OA/EA`:
  - góc là cung tròn; có cung "vượt" ở chỗ hai ống bắt chéo;
  - kích thước nằm trong MULTILEADER, ví dụ `SAD-1200x800 / RAD-1200x700` hay `EAD-150ø`;
  - số miệng gió ghi kiểu `105x(SAG WITH HEPA-600x600)`.
- Ống gió tươi (`OAD`) nằm trên layer SA, nên nhãn bị gán theo hệ ghi trên nhãn và báo lỗi
  `system_mismatch`.
- Các nhánh lặp kiểu "điển hình" không có nhãn, nên M-4-10~11 chỉ có 69% chiều dài có kích
  thước. M-4-12~14 đạt 85%.
- Kết quả `HVACDUCTLINE` (bảng dưới) đều chạy không giao diện trên bản sao, không có lỗi ghi.

  | Bản vẽ | Số mạng | Tuyến vẽ được |
  | --- | --- | --- |
  | M-4-12~14 | 48 | 89/89 |
  | M-4-10~11 | 37 | 258/296 |

**Bài học khi đọc nhãn**
- Cắt nét tại chữ T, và cắt ở giữa hai nhãn khác kích thước trên cùng một đoạn (chỗ đổi
  tiết diện mà nét đơn không vẽ).
- Coi tuyến đi thẳng qua chữ T là cùng một tuyến.
- Phát hiện nét trùng trước khi gán nhãn.
- Nếu không có ống đúng hệ thì cho nhãn gán sang ống cùng loại ở gần (lượt nới lỏng).
- Đọc tên tờ trong paper space để nhận ra sơ đồ nguyên lý.

### 7.7 Tài liệu .NET của ZWCAD 2026 (28/11)
- **Migration Guide:**
  - Thay `AcCoreMgd`/`AcDbMgd`/`AcMgd` bằng `ZwManaged.dll` + `ZwDatabaseMgd.dll`.
  - Đổi `Autodesk.AutoCAD` → `ZwSoft.ZwCAD`, `Acad` → `Zcad`.
  - API .NET của ZWCAD 2025–2026 tương thích AutoCAD 2024, chạy .NET Framework 4.7 (DLL
    build 4.8 vẫn nạp được, đã kiểm). Không còn bản 32-bit.
  - Registry: `HKCU\Software\ZWSOFT\ZWCAD\2026\<ngôn ngữ>`. ZWCAD không có `ACADVER`, dùng
    `VERNUM`. File mặc định đổi tên: `zwcad.lin`, `zwcad.pat`, `zwcad.pgp`, `ZWCAD2026.lsp`.
  - Tự nạp DLL: registry `...\Applications\<tên>` với `MANAGED=1`, `LOADER`, `LOADCTRLS`,
    hoặc `ZWCAD2026.lsp`, Startup Suite, `zwcad.exe /b script.scr`. Không hỗ trợ `.bundle`.
- **Developer Guide:** hướng dẫn theo chủ đề (database, entity, xdata, selection, jig,
  dialog, ribbon, sự kiện, overrule, COM).
  - Bản **Standard không nạp được DLL**.
  - Không có console chạy ngầm như `accoreconsole`.
  - Breakpoint trong dialog hoặc jig chỉ dừng khi chạy lệnh qua `NETDEBUG`.
- **Reference** (`ZRX_Mgd.chm`, khoảng 3 400 trang): tra API theo lớp. `TransientManager`
  không có trang nào nhưng có trong DLL và chạy được.
- **Khác biệt đo được khi test:**
  - Mở template như một bản vẽ thì ZWCAD hiện hộp thoại "Missing SHX Files", chặn script.
    Test đọc template vào database chạy ngầm.
  - Lỗi `SendStringToExecute` mất dấu xuống dòng khi chạy bằng script (mục 4.2.5).
  - ZWCAD vẫn bắt điểm (osnap) vào toạ độ nhập tay.
  - `ZWCAD.exe` trả mã 1 dù thoát bình thường.
  - `Utils.IsCommandDefined` luôn trả False.
  - Tên DXF của bảng vẫn là `ACAD_TABLE`.

## 8. Mẹo môi trường

- AutoCAD giữ DLL đã nạp tới khi thoát; build xong phải khởi động lại AutoCAD.
- Debug: VS Code chính hãng, attach `acad.exe` kiểu `clr`. Antigravity không debug được.
- Startup Suite của APPLOAD không nạp `.dll` ổn định; dùng `.lsp` gọi `NETLOAD` hoặc
  registry demand-load.
- `accoreconsole`: luôn chạy với `/isolate`, trên **bản sao**; với bản vẽ lỗi chạy
  `_.AUDIT` `_Y` trước `_.DXFOUT`; kiểm tra file DXF kết thúc bằng `EOF`; chạy từ PowerShell
  bằng `Start-Process` (Git Bash làm hỏng tham số bắt đầu bằng `/`).
- Console Windows dùng cp1252: Python in tiếng Việt phải `sys.stdout.reconfigure(encoding="utf-8")`;
  `python -I` bỏ qua `PYTHONIOENCODING`. PowerShell bỏ dấu ngoặc kép khi truyền code cho
  `python -c`, nên ghi code ra file script.
- `mcp` 2.x: `FastMCP` đổi thành `MCPServer` (`mcp.server.mcpserver`); lỗi phải ném
  `ToolError` thì model mới thấy nội dung; server stdio không được in ra stdout.
- Usage tính theo tài khoản (cửa sổ 5 giờ và theo tuần), không reset khi mở session mới.
- Copilot tự duyệt tool (24/11):
  - Ở hộp xác nhận, bấm mũi tên cạnh **Allow** rồi chọn **Allow in this Workspace** cho từng tool `hvac-cad`. Đây là cách khuyên dùng.
  - Setting `chat.tools.global.autoApprove` hoặc chế độ **Autopilot** duyệt **mọi** tool, kể cả sửa file và terminal, nên không khuyên dùng với bản vẽ khách hàng.
  - Lệnh "Reset Tool Confirmations" xoá các quyền đã cho.
- Script Python sinh code C#: ký tự `\n` trong chuỗi Python dễ bị biến thành xuống dòng
  thật; sửa file `.cs` bằng công cụ Edit thay cho script.
- ZWCAD (28/11):
  - ZWCAD cũng giữ DLL đã nạp tới khi thoát; tắt ZWCAD trước khi build lại bản Zw.
  - Debug: attach `ZWCAD.exe` kiểu `clr`. Breakpoint trong dialog thì chạy lệnh qua
    `NETDEBUG`. Breakpoint đặt trong `cad_addin/src` phải khớp nhờ `#line` (chưa thử).
  - Chạy test: `powershell -File tests\Zw\run-zw-tests.ps1 -Suite all` (hoặc `smoke`,
    `writers`, `scripted`, `bridge`, `palette`), `powershell -File tests\Scripted\run-acad-scripted.ps1`,
    `powershell -File tests\run-core-tests.ps1`. Log ở `%TEMP%\HvacAiZwTests\`.
  - **Gỡ khoá tự nạp ZWCAD trước khi chạy `run-zw-tests.ps1`** (`register-zwcad.ps1 -Unregister`),
    đăng ký lại sau; nếu không, phiên test nạp add-in hai lần và kiểm "loaded exactly once" của smoke
    thất bại. Runner tự build add-in vào `%TEMP%\HvacAiZwTests\build\addin`, nên ZWCAD đang giữ DLL trong
    `bin\Zw\...` không làm hỏng build.
  - **Hộp "ZWCAD Crashed in your last running"** hiện ở lần mở ZWCAD sau một phiên bị dừng bằng
    Stop-Process (suite `norm` không tự thoát). Runner tự bấm "No" trong phiên nó mở (không gửi gì, không
    tick "Remember") và chạy `norm` cuối trong `-Suite all`. ZWCAD của người dùng có thể hiện hộp này ở
    lần mở kế tiếp: bấm "No".
  - Suite `palette` mở ZWCAD có cửa sổ thật (PaletteSet, rồi form); accoreconsole không có `PaletteSet`,
    nên phía AutoCAD chỉ kiểm không cửa sổ (`HVACAI_REVIEW_HOST=none`, `run-acad-spike.ps1`).
- **Build add-in luôn có `-p:Platform=x64`** (ra `cad_addin\bin\x64\Debug\net48\`, thư mục `start.scr` và
  khoá tự nạp AutoCAD trên máy `Admin` dùng từ 30/11). Build thiếu tham số này ra `bin\Debug\net48\`, và
  AutoCAD có thể nạp một DLL cũ. `main.py --cad-status` báo giờ sửa của từng bản build.
- **Ổ C đầy làm test treo** (máy `Admin`, 30/11): hồ sơ `/isolate` của accoreconsole cần khoảng 500 MB, một
  lần chạy treo tới hết hạn vì `Copy-Item` hết chỗ. Đặt `TEMP`/`TMP` của tiến trình PowerShell chạy test sang
  ổ khác (máy `Admin`: `D:\hvac_tmp`; không đổi cấu hình máy) và xoá thư mục test cũ trong `%TEMP%`
  (`HvacScripted`, `HvacAiZwTests`) sau mỗi lần chạy.
- `mep_map` đọc được bản vẽ ngoài `CAD/` nếu đưa đường dẫn đầy đủ; muốn `list_drawings`
  liệt kê thì thêm thư mục vào `drawing_dirs` trong `aitools_config.json`.
- Cầu nối AI có sự cố (`hvac-cad` báo `CONNECTION_CLOSED`, Copilot không thấy tool `cad_*`, "không
  có phiên nào", `busy`, `pending`, `document_changed`, `nothing_selected`, `version`…): bảng
  "Xử lý sự cố" ở `docs/AI_BRIDGE_GUIDE.md` mục 5; log mỗi yêu cầu ở
  `%LOCALAPPDATA%\HvacAiCad\bridge\log\<ngày>.jsonl`. `CONNECTION_CLOSED` trong Claude Code: kiểm
  đường dẫn trong `.mcp.json` và `venv`, rồi khởi động lại Claude Code.
