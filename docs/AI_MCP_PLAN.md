# Kế hoạch phần AI (4 phase)

Lập ngày 22/11/2026, dựa trên đề xuất MCP ngày 21/11 (memory `ai-mcp-integration`) và chuỗi
lệnh đã có: `HVACROOMS` → `HVACLOAD` → `HVACPLACEUNITS` → `HVACROUTEDRAFT` →
`HVACREFRIG` / `HVACDRAIN` / `HVACPOWERWIRE` → `HVACQTO`. Đến 30/11: Phase 1 xong, Phase 2
(`docs/PHASE2_PLAN.md`, duyệt 29/11) xong cả 7 bước, chỉ còn người dùng thử tay.

## Nguyên tắc (giữ ở mọi phase)

- **AI nằm trên các lệnh đã có, không viết lại.** Hình học vẫn do code tất định (tầng 0,
  polygonize, các bộ làm sạch ống). AI chỉ chọn, gợi ý, kiểm tra và đặt tên.
- **AI không chạy trong AutoCAD.** Model chạy ở host (đã chọn VS Code + GitHub Copilot; Claude
  Desktop / Claude Code cũng dùng được, hoặc LM Studio khi cần offline). Add-in chỉ nói chuyện qua file hoặc named pipe.
- **Mọi thao tác ghi vào bản vẽ đều qua preview và Yes/No trong AutoCAD**, một nhóm Undo.
  Không có tool chạy LISP hay lệnh tuỳ ý.
- **Mỗi lần người dùng xác nhận được lưu lại làm dữ liệu** để đo và cải thiện về sau.

```
VS Code + Copilot agent mode (model)
        │  MCP (stdio)
        ▼
mcp_server.py (Python, venv) ── file tools ──► arch_rooms.py, heat_load.py, render PNG, accoreconsole
        │  named pipe \\.\pipe\HvacAiCad (phase 2)
        ▼
Add-in (AutoCAD) ── chạy Core/Writer có sẵn khi CMDACTIVE = 0 ── preview + Yes/No
```

## Trạng thái (cập nhật 30/11/2026)

- Người dùng chọn host **VS Code + GitHub Copilot Free**, bắt đầu Phase 1 rồi Phase 2, và
  dùng 5 bản vẽ trong `CAD/` làm bộ đánh giá.
- **Phase 1 đã xong** (23/11): `mcp_server.py` + `aitools/`, chạy được trên cả 5 bản vẽ (chuyển
  DWG 2–13 s; tổng quan 8–118 s, có lưu đệm; thống kê layer 15–23 KB JSON). Chưa chạy thử trong
  Copilot.
- **Đợt chỉnh Phase 1 (A5) đã xong** (29/11, commit `a8db2cf`): đánh dấu tool chỉ đọc/phá huỷ,
  báo tiến độ, đầu ra có cấu trúc (`aitools/schemas.py`), prompt mẫu `hvac_assistant`, dò
  thư mục cài AutoCAD qua registry (`AcadLocation`) cho `accoreconsole`. Toàn bộ test Python:
  82 qua (29/11); 111 qua (30/11, sau giai đoạn C2).
- **Phase 2 (A6): kế hoạch đã duyệt 29/11** (`docs/PHASE2_PLAN.md`, mục 8 "Quyết định 29/11";
  khoảng 6,5 session; bỏ đường đọc qua COM vì cầu nối đã làm được việc đó). **Bước 1–5 (MVP) xong
  29/11 trên máy PC** (17 tool MCP; kiểm đầu-cuối như Copilot bằng `tests/BridgeCoreTests/Acad/run-e2e-real.ps1`);
  hướng dẫn `docs/AI_BRIDGE_GUIDE.md`, thử tay `docs/MANUAL_TESTS.md`. **Bước 6** (phòng → tải → dàn lạnh →
  tuyến: `propose_rooms`, `propose_loads`, `propose_units`, `propose_routes`) **xong 30/11 trên máy PC**, nâng
  lên **21 tool MCP**; **bước 7** (build ZWCAD, suite `bridge`) **xong 30/11 trên máy Admin**. Chỉ còn người
  dùng thử tay (T1–T10, T31–T32, T35–T40, T45–T47 trong `docs/MANUAL_TESTS.md`).
  - **Làm lần lượt, MVP trước:** cầu nối + `propose_norm`, `propose_ductline`, `export_boq`
    (khoảng 4,5 session), người dùng thử tay, rồi phòng → tải → dàn lạnh → tuyến.
  - Cầu nối bật bằng tay với `HVACAIBRIDGE` (`autostart` tuỳ chọn, mặc định tắt).
  - `export_boq` hiện hộp Save trong CAD mỗi lần; Cancel trả `cancelled` cho AI.
  - Chưa chọn gì thì tool từ chối (`nothing_selected`), AI nhắc người dùng chọn trước.
  - Thiết lập AI truyền vào không lưu thành giá trị nhớ của dialog.
- **Tính cỡ và cửa sổ duyệt** (`docs/SIZING_REVIEW_PLAN.md`, duyệt 30/11): giai đoạn P0 (spike palette),
  C1 (cửa sổ duyệt phòng, `HVACREVIEW`) và C2 (`propose_rooms` mở cửa sổ duyệt, kết thúc đọc bằng
  `cad_result`) xong 30/11 trên máy Admin; **kế tiếp C3**, rồi D1, D2, A1–A2, B1–B2 (E để sau).
- `.vscode/mcp.json` không có server nào: người dùng xoá mục `hvac-cad` ở commit `97a8807` (30/11), **quyết định có
  chủ ý** (thư mục repo là `AI_CAD` trên cả hai máy; server MCP của Claude Code lấy từ `.mcp.json`). Không thêm lại
  (lần thêm lại nhầm `5c701e2` đã hoàn tác ở `42b18b7`).
- **A7 = cách B** (29/11): `HVACNORM`, `HVACDUCTLINE`, `HVACQTO` thành tool cho host qua cầu nối
  Phase 2, chạy trên bản vẽ đang mở. Cách A (`process_drawing` chạy headless trên bản sao) bị bỏ.
- **Đang chờ người dùng quyết định**: có làm khung chat ngay trong AutoCAD (lệnh `HVACAI`,
  khung dock, gọi Claude API trả theo lượng dùng qua một tiến trình Python ngoài AutoCAD,
  đề xuất có nút Xem/Áp dụng/Bỏ; nay thuộc Phase 3) không, và có tạo tài khoản Claude API với
  giới hạn chi phí không. Copilot Free không có API cho ứng dụng tự viết.

### Chuẩn hoá ống và lập lại BOQ (yêu cầu 23/11/2026)

Kế hoạch đã được người dùng duyệt:
- Chỉ thêm 1 tool MCP là `mep_map`.
- Thêm 2 lệnh AutoCAD:
  - `HVACNORM`: chuẩn hoá ống và ống gió nét đơn, có preview và Yes/No;
  - `HVACDUCTLINE`: vẽ ống gió từ nét đơn.
- `HVACQTO` được mở rộng để đọc xdata, đếm SPLINE/ARC, đặt tiền tố cho vật liệu khác BOQ, và thêm loại ống cấp thoát nước khi nhập chiều cao ống đứng.

Quyết định của người dùng:
- Không tạo layer mới.
- Ống có vật liệu trùng BOQ được chuyển sang layer `EIA_1` có sẵn.
- Ống có vật liệu khác giữ layer cũ. Trong BOQ, dòng của nó có dạng `<mã hệ> - <mô tả>`.
- Ghi đè màu hoặc kiểu nét bị coi là lỗi.
- Chiều cao ống đứng do người dùng nhập.

Trạng thái:
- **Bước 1 xong**: `mep_normalize.py`, `aitools/mep.py`, tool `mep_map`, và các test.
- Kết quả trên bộ bản vẽ thầu M-1, M-4 (tỉ lệ chiều dài có kích thước, gồm cả mức đoán):

  | Bản vẽ | Tỉ lệ có kích thước |
  |---|---|
  | Cấp nước M-1-03~06 | 99% |
  | Thoát nước M-1-07~10 | 85% |
  | Ống gió M-4-12~14 | 85% |
  | Ống gió M-4-10~11 | 69% |

  Phần còn thiếu của M-4-10~11 là các nhánh "điển hình" không có nhãn.
- **Bước 2 xong** (23/11), chưa thử tay trong AutoCAD:
  - lệnh `HVACNORM`;
  - `HVACQTO` đọc được tag kích thước, đếm SPLINE và ARC, đặt tiền tố hệ cho ống khác vật liệu, và có thêm loại ống đứng cấp thoát nước;
  - test không giao diện trong accoreconsole qua trên cả 2021 và 2024. Trên bản sao M-1-07~10 và M-4-12~14, không có nét nào bị lỗi khi cắt hoặc bị mất.
- **Bước 3 xong** (23/11): lệnh `HVACDUCTLINE` vẽ ống gió từ nét đơn. Chưa thử tay trong AutoCAD.
  - Trên bản sao M-4-12~14: 48 mạng, 89/89 tuyến vẽ được.
  - Trên bản sao M-4-10~11: 258/296 tuyến vẽ được. Các tuyến còn lại có nhánh quá ngắn cho tap và cút, hoặc có chỗ vòng gấp; chúng giữ nét đơn và được báo đỏ.

## Phase 1 — MCP server chỉ đọc file (không sửa add-in)

**Mục tiêu:** hỏi được AI về một bản vẽ: "bản vẽ này có những mặt bằng nào, layer nào là tường,
tầng 9 có bao nhiêu phòng, tải lạnh bao nhiêu".

- `mcp_server.py` (FastMCP, gói `mcp` cài vào `venv`) với các tool:
  - `convert_dwg(path)`: chuyển **bản sao** DWG sang DXF bằng `accoreconsole` (có `/isolate`).
  - `drawing_overview(dxf)`: các mặt bằng tìm được (tái dùng `arch_extract`), tiêu đề, tầng.
  - `layer_profile(dxf, region)`: thống kê từng layer: số đối tượng, tổng chiều dài, kiểu nét,
    khoảng cách cặp nét song song phổ biến (dấu hiệu tường), chữ mẫu. Đây là đầu vào chính để
    AI đoán vai trò layer.
  - `render_region(dxf, region, layers, overlay)`: ảnh PNG một vùng (matplotlib), có thể phủ
    phòng tìm được, để model có thị giác nhìn.
  - `find_rooms(dxf, region, wall_layers)`: gọi `arch_rooms.run_request`.
  - `cooling_load(rooms, table)`: gọi `heat_load.py`.
- Cấu hình host: `claude_desktop_config.json` (Claude Desktop) và `.mcp.json` (Claude Code).
- **Kiểm tra:** test Python gọi trực tiếp từng tool trên DXF tự sinh và bản sao `P-KT`; thử
  trong Claude Desktop với câu hỏi mẫu.
- **Xong khi:** trên `P-KT`, AI tự gợi ý được bộ layer tường gần với bộ bạn đã tick tay, và chạy
  ra phòng, tải lạnh mà không cần mở AutoCAD.
- **Khối lượng:** nhỏ, khoảng một session.
- **Đã làm:** Phase 1 xong 23/11 (9 tool, gồm `mep_map`); host thực tế là VS Code + Copilot
  (`.vscode/mcp.json`), không phải Claude Desktop. Đợt chỉnh 29/11 (A5, `a8db2cf`): annotations
  chỉ đọc/phá huỷ, tiến độ, đầu ra có cấu trúc, prompt `hvac_assistant`, dò `AcadLocation`.

## Phase 2 — Cầu nối add-in (AI thao tác trên bản vẽ đang mở)

> **Bản chi tiết:** `docs/PHASE2_PLAN.md` (29/11, **đã duyệt 29/11**, MVP trước). Phần dưới
> là phác thảo ban đầu ngày 22/11; khi khác nhau thì theo bản chi tiết. Theo quyết định A7 (cách
> B), `HVACNORM`, `HVACDUCTLINE` và `HVACQTO` cũng thành tool qua cầu nối này
> (`propose_norm`, `propose_ductline`, `export_boq`).

**Mục tiêu:** AI làm việc trên bản vẽ đang mở trong AutoCAD (hoặc ZWCAD) qua các lệnh có sẵn,
bạn duyệt từng bước.

- Trong add-in: lệnh `HVACAIBRIDGE` bật một named pipe server. Yêu cầu được xếp hàng và chạy
  trên luồng chính của AutoCAD khi không có lệnh nào đang chạy (`CMDACTIVE = 0`).
- Tool đọc: thông tin bản vẽ, vùng chọn hiện tại (xuất snapshot như `HVACROOMS`), danh sách
  phòng (`HVACAI_ROOM` / `HVACAI_LOAD`), dàn lạnh (`HVACAI_PLACED`), dàn nóng, ống đứng.
- Tool ghi dạng **đề xuất**: `propose_rooms`, `propose_loads`, `propose_units`,
  `propose_routes`. Add-in hiện preview bằng transient, bạn chọn Yes/No ngay trong AutoCAD, rồi
  dùng lại các Writer có sẵn (`RoomsWriter`, `LoadWriter`, `UnitPlacementWriter`,
  `RouteDraftWriter`). Mỗi đề xuất là một nhóm Undo.
- Mọi yêu cầu đều được ghi log (thời gian, tool, kết quả, bạn chọn Yes hay No).
- **Kiểm tra:** test C# cho giao thức thông điệp (không cần AutoCAD), test Python với server
  giả, và thử tay trong AutoCAD.
- **Xong khi:** từ VS Code + Copilot (chế độ Agent) bạn nói "tìm phòng tầng đang chọn, tính tải,
  đặt dàn lạnh", AI gọi lần lượt các bước, mỗi bước bạn bấm Yes trong AutoCAD.
- **Khối lượng:** ước tính ban đầu khoảng hai session; bản chi tiết ước tính khoảng 6,5 session
  (MVP khoảng 4,5).

## Phase 3 — AI hỗ trợ nhận dạng và vòng dữ liệu

**Mục tiêu:** giảm các lỗi còn lại của tầng 0 và `HVACLOAD`, và đo được mức cải thiện.

- **Vai trò layer:** model đọc `layer_profile` và ảnh, đề xuất layer nào là tường, cửa, kính,
  mặt tiền, nội thất, rồi tick sẵn trong hộp thoại `HVACROOMS`. Bạn xác nhận.
- **Soát kết quả bằng ảnh:** phủ phòng lên ảnh mặt bằng. Model chỉ ra phòng bị rò, phòng bị gộp,
  hộp kỹ thuật bị thiếu, và đề xuất nét `HVAC-ROOM-SPLIT` hoặc thêm layer rồi chạy lại.
- **Tên và loại phòng:** model sửa tên nhặt nhầm (ví dụ mã cửa "r2650c1700- dạ1000") và phân loại
  phòng cho `HVACLOAD` từ tên, diện tích và chữ xung quanh. Bạn duyệt trong bảng.
- **Luật tất định mới:** một nét nối hai đầu tường được coi là ô mở (đã ghi ở đề xuất 21/11).
- **Vòng dữ liệu:** mỗi lần bạn xác nhận được lưu thành JSONL gồm vai trò layer, các chỉnh sửa
  và phòng cuối cùng. Dựng bộ đánh giá 3–5 bản vẽ có đáp án để so "chỉ luật" với "luật + AI".
  Khi đủ dữ liệu, huấn luyện một bộ phân loại vai trò layer nhỏ chạy offline (scikit-learn đã có
  trong venv), để bớt phụ thuộc model đám mây.
- **Xong khi:** trên bộ đánh giá, tỉ lệ phòng đúng tăng rõ so với chỉ luật, và số lần bạn phải
  sửa tay giảm.
- **Khối lượng:** lớn. Cần bạn cung cấp và xác nhận đáp án cho vài bản vẽ.

## Phase 4 — Ống gió và tối ưu tuyến

**Mục tiêu:** mở rộng sang ống gió và để AI chọn phương án tuyến tốt nhất.

- **Ống gió:** với FCU nối ống gió hoặc AHU, AI đề xuất tuyến ống gió chính theo hành lang từ
  hình học phòng. Python tính kích thước theo phương pháp ma sát đều. Việc vẽ dùng lõi
  `HVACDUCT` có sẵn (`DuctRouteSession`, phụ kiện theo SMACNA) qua cầu nối.
- **Tối ưu tuyến:** thuật toán sinh vài phương án tuyến ống ga, nước ngưng và dây điện, gồm cả
  tuyến đi theo hành lang. AI xếp hạng theo quy tắc (khoảng cách bộ chia, chiều dài tối đa
  40 m, số lần cắt phòng) và giải thích lựa chọn. Bạn chọn.
- **Kiểm tra cuối:** chạy bộ luật kiểm tra bản vẽ (pipeline `rules.py`) trên kết quả, rồi
  `HVACQTO` để ra bảng khối lượng.
- **Khối lượng:** lớn.

## Các câu hỏi ban đầu (22/11) và quyết định

1. **Host:** đã chốt **VS Code + GitHub Copilot Free** (`.vscode/mcp.json`).
2. **Dữ liệu bản vẽ gửi lên AI đám mây:** đã chốt bằng các chế độ bảo mật `normal` / `redact` /
   `numbers_only` trong Phase 1; mức trong `aitools_config.json` là mức tối thiểu, mỗi lần gọi
   chỉ được siết thêm. Dự án mật dùng `numbers_only`.
3. **Làm phase nào trước:** đã chốt Phase 1 rồi Phase 2.
4. **Bộ đánh giá cho Phase 3:** đã chốt là **5 bản vẽ trong `CAD/`**. Đáp án phòng cho từng bản
   vẽ vẫn cần bạn xác nhận khi bắt đầu Phase 3.
