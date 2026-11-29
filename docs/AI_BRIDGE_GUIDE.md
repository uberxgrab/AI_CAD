# Hướng dẫn dùng cầu nối AI (Phase 2 MVP) qua Copilot

Tài liệu cho người dùng, viết ngày 29/11/2026 (Phase 2 bước 5, `docs/PHASE2_PLAN.md`). Cầu nối cho phép
GitHub Copilot (VS Code, agent mode) làm việc trên **bản vẽ đang mở** trong AutoCAD: chuẩn hoá ống của tư vấn
khác, vẽ ống gió từ nét đơn, xuất BOQ. Mọi thay đổi đều hiện preview trong CAD và chỉ được ghi khi bạn bấm
**Yes trong CAD**. AI không bao giờ nhận file DWG; nó chỉ thấy số liệu tóm tắt.

Danh sách thử tay (đánh dấu từng bước) nằm ở `docs/MANUAL_TESTS.md`, phần 1.

## 1. Cài đặt (một lần)

1. **Python:** repo có sẵn `venv`. `pywin32` (client named pipe) phải có trong venv:
   `venv\Scripts\python.exe -c "import win32pipe"` không báo lỗi là được. Nếu thiếu:
   `venv\Scripts\python.exe -m pip install pywin32==312`.
2. **VS Code:** mở thư mục `C:\Users\Admin\AI_CAD`. File `.vscode/mcp.json` đã có server `hvac-cad`
   (chạy `venv\Scripts\python.exe mcp_server.py`). Sau mỗi lần cập nhật repo: `Ctrl+Shift+P` →
   **Developer: Reload Window**, rồi `Ctrl+Shift+P` → **MCP: List Servers** → `hvac-cad` phải ở trạng thái
   Running. Trong khung chat Copilot chọn chế độ **Agent**, bấm biểu tượng công cụ: phải thấy 17 tool, trong
   đó có `cad_sessions`, `cad_selection`, `propose_norm`, `propose_ductline`, `export_boq`, `cad_result`.
3. **AutoCAD 2021 (máy PC):** đóng AutoCAD nếu đang nạp bản add-in cũ (AutoCAD không thay được DLL đã nạp).
   Mở AutoCAD, gõ `NETLOAD` và chọn
   `C:\Users\Admin\AI_CAD\cad_addin\bin\x64\Debug\net48\HvacAiCadAddin.dll`.
   - Nếu AutoCAD tự nạp add-in từ registry (khoá `HKCU\...\Applications\HvacAiCadAddin`), kiểm tra khoá đó trỏ tới
     đúng file trên; nếu trỏ tới bản cũ thì bản cũ được nạp và không có lệnh `HVACAIBRIDGE`.
4. **Mở BẢN SAO bản vẽ** (không làm trên bản gốc của bộ hồ sơ thầu), rồi gõ `HVACAIBRIDGE` → `Start`.
   Dòng lệnh báo tên pipe `\\.\pipe\HvacAiCad-<pid>`. `HVACAIBRIDGE` → `Status` xem trạng thái, `Stop` tắt.
   Cầu nối không tự bật (quyết định 29/11); `Autostart` → `On` thì lần sau nạp add-in sẽ tự bật.

## 2. Nguyên tắc khi làm việc

- **Chọn trước, hỏi sau.** Quét chọn (window/crossing) các đối tượng cần xử lý trong CAD, **rồi** mới gõ yêu
  cầu cho Copilot. Chưa chọn gì thì tool từ chối ngay, CAD không hỏi gì; Copilot sẽ nhắc bạn chọn.
- **Yes/No luôn ở CAD.** Copilot chỉ đề xuất; preview hiện trong CAD, bạn trả lời ở dòng lệnh CAD. No hoặc Esc
  thì không có gì được ghi, và Copilot không được tự gọi lại.
- **Một đề xuất = một nhóm Undo.** Gõ `U` một lần trong CAD là hoàn tác đúng bước đó.
- **Đừng gõ lệnh khác** trong CAD khi Copilot đang chờ CAD (yêu cầu sẽ chờ, quá hạn thì báo `busy`).
- Thiết lập mà Copilot truyền vào (hệ số dự phòng, cỡ mặc định...) **không** ghi đè giá trị nhớ của các dialog.

## 3. Các luồng và câu hỏi mẫu

### 3.1 Kiểm tra kết nối

> "Kiểm tra phiên CAD đang chạy và cho tôi biết bản vẽ đang mở."

Copilot gọi `cad_sessions` (và `cad_drawing_info`). Kết quả: 1 phiên, tên bản vẽ, số layer. Nếu có 2 phiên
(ví dụ AutoCAD và ZWCAD cùng mở cầu nối), Copilot phải **hỏi bạn** dùng phiên nào.

### 3.2 Chuẩn hoá ống của tư vấn khác (`propose_norm`)

Trên bản sao M-1-07~10: quét chọn vùng ống thoát nước (cả nhãn kích thước), rồi:

> "Chuẩn hoá ống trong vùng đang chọn."

1. Lần đầu chưa có map: Copilot nhận `needs_map` và trình bày bảng **layer → hệ thống** (ví dụ
   `0-M-WD-DARK → WW`, `0-M-WD-BLACK → WW`, `0-M-WW-BLACK → WW`). Bản vẽ chưa bị đổi gì.
2. Bạn xác nhận hoặc sửa bảng, đặt tên map: "Đúng rồi, lưu map tên M1-thoat-nuoc rồi chuẩn hoá."
3. Copilot gọi lại `propose_norm(layer_map=..., map_name="M1-thoat-nuoc")`. CAD hiện preview màu như
   `HVACNORM`: xanh lá = chuyển layer, cyan = gắn tag kích thước, đỏ = xoá nét trùng, tím = đưa màu/kiểu
   nét về ByLayer, xám = không có kích thước, vòng vàng = chỗ hở.
4. Bạn bấm **Yes** (hoặc No) trong CAD. Copilot báo số nét đã gắn tag, chuyển layer, cắt, xoá.

Lần sau chỉ cần: "Chuẩn hoá theo map M1-thoat-nuoc."

### 3.3 Vẽ ống gió từ nét đơn (`propose_ductline`)

Trên bản sao M-4-12~14: nên chuẩn hoá trước (như 3.2, map `M-HVAC-DUCT-EA → EA`, `M-HVAC-DUCT-SA → SA`) để
nét đơn có tag kích thước. Sau đó quét chọn **một mạng** ống gió (một hệ, ví dụ một mạng EA), rồi:

> "Vẽ ống gió cho mạng đang chọn, cỡ mặc định 300x300."

CAD hỏi `Pick the start of the network (the fan / AHU end)`: **bấm vào đầu quạt/AHU trong CAD**. Preview hiện
block ống gió, cút, côn, tap; bấm Yes. Copilot báo số tuyến vẽ được, số tuyến lỗi và lý do (tuyến quá ngắn cho
phụ kiện thì giữ nét đơn, báo đỏ).

### 3.4 Xuất BOQ (`export_boq`)

Quét chọn vùng cần bóc khối lượng, rồi:

> "Xuất BOQ vùng này, hệ số dự phòng 1,05."

CAD mở **hộp Save** (như `HVACQTO`): bạn chọn thư mục và tên file `.xml`. Copilot báo tên file và số dòng theo
nhóm (thiết bị, ống gió theo cỡ, thép, đồng, uPVC, ống khác). Bấm Cancel ở hộp Save thì Copilot nhận
`cancelled`, không có file nào được ghi. Bản vẽ không bị đổi.

### 3.5 Khi bạn trả lời chậm

Nếu bạn để preview hoặc hộp Save mở quá 240 s, tool trả `pending` để Copilot khỏi bị ngắt. Trả lời trong CAD
xong thì nói: "Tôi đã bấm Yes, đọc kết quả đi." Copilot gọi `cad_result(id)` và nhận kết quả cuối.

## 4. Log và file tạm

| Gì | Ở đâu |
|---|---|
| Phiên cầu nối đang chạy | `%LOCALAPPDATA%\HvacAiCad\bridge\sessions\<pid>.json` (mất khi `Stop` hoặc thoát CAD) |
| Log của CAD: mỗi yêu cầu một dòng (tool, tham số không có hình học, thời lượng, trạng thái, **câu trả lời Yes/No/Esc**, số đếm) | `%LOCALAPPDATA%\HvacAiCad\bridge\log\<ngày>.jsonl` |
| Log của Python (MCP server) | `%LOCALAPPDATA%\HvacAiCad\work\bridge.jsonl` và `work\mcp_server.log` |
| Snapshot DXF của vùng chọn (chỉ nằm trên máy) | `%LOCALAPPDATA%\HvacAiCad\work\bridge\<id>\` |
| Map dự án đã lưu | `%LOCALAPPDATA%\HvacAiCad\mep_maps\<tên>.json` |

## 5. Xử lý sự cố

| Hiện tượng | Nguyên nhân thường gặp | Cách làm |
|---|---|---|
| VS Code báo `hvac-cad` **CONNECTION_CLOSED** / server không chạy | Đường dẫn `venv` sai (repo bị đổi chỗ, venv tạo ở chỗ khác), thiếu gói trong venv | Repo phải ở `C:\Users\Admin\AI_CAD`; tạo lại venv nếu đã chuyển thư mục; `MCP: List Servers` → `hvac-cad` → Show Output xem lỗi; Reload Window |
| Copilot không thấy tool `cad_*` | Chưa reload sau khi cập nhật repo | Developer: Reload Window, rồi MCP: List Servers |
| "Không có phiên nào" | Chưa gõ `HVACAIBRIDGE` → `Start`, hoặc AutoCAD nạp add-in cũ | `HVACAIBRIDGE` → `Status`; nếu lệnh không có thì `NETLOAD` đúng DLL (mục 1.3) |
| Copilot hỏi chọn phiên | Có từ 2 CAD đang bật cầu nối | Trả lời phiên nào (pid hoặc AutoCAD/ZWCAD), hoặc `Stop` một bên |
| "Chưa có đối tượng nào được chọn" (`nothing_selected`) | Chọn sau khi hỏi, hoặc vùng chọn bị bỏ (Esc) | Quét chọn trong CAD rồi bảo Copilot làm lại |
| `busy` | CAD đang chạy lệnh khác hoặc đang chờ bạn ở dấu nhắc khác quá thời gian chờ (120 s) | Kết thúc lệnh đang chạy (Esc), rồi bảo Copilot làm lại |
| `pending` | Bạn chưa trả lời preview/hộp Save trong 240 s | Trả lời trong CAD, rồi bảo Copilot đọc kết quả (`cad_result`) |
| `document_changed` | Đã đổi sang bản vẽ khác giữa chừng | Quay lại bản vẽ cũ, hoặc chọn lại và gọi lại tool |
| `failed` ... "HVACAIRUN did not start within 5 s" | Gõ chen một lệnh đúng lúc cầu nối gửi lệnh | Không có gì bị ghi; bảo Copilot làm lại |
| `failed` khi ghi BOQ | File `.xml` đang mở trong Excel | Đóng file trong Excel, làm lại |
| `version` | Add-in và Python khác phiên bản giao thức | Khởi động lại AutoCAD, `NETLOAD` DLL mới |

## 6. Đã kiểm tự động gì (để bạn tập trung vào phần cần màn hình)

`tests\BridgeCoreTests\Acad\run-e2e-real.ps1 -Drawings <thư mục bản vẽ thầu>` chạy toàn bộ luồng trên **bản sao**
M-1-07~10 và M-4-12~14 trong `accoreconsole` của AutoCAD 2021, với Copilot được thay bằng chính client MCP stdio:
mọi tool ở mục 3, câu trả lời yes/no/cancel giả lập, `pending` → `cad_result`, `busy`, hai phiên, Undo, log. Kết
quả 29/11: 103/103 qua. Những gì **chỉ thử tay được**: preview trên màn hình, hộp Save thật (kể cả hỏi ghi đè),
bấm điểm bằng chuột/osnap, câu Yes/No do người trả lời, đường Idle + `HVACAIRUN` trong AutoCAD thật, giao diện và
giới hạn thời gian của Copilot, ZWCAD. Xem `docs/MANUAL_TESTS.md`.
