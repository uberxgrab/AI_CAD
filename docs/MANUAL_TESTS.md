# Danh sách thử tay còn nợ

Lập ngày 29/11/2026 theo yêu cầu của người dùng: "những phần thử tay chưa làm được, hãy note lại để t làm vào lúc
khác". Người dùng **chưa thử tay gì** từ khi xong `HVACPIPESIZE` (19/11). File này gom mọi thứ cần thử tay từ
`HVACPIPESIZE` trở đi vào một chỗ, theo thứ tự ưu tiên. Đánh dấu `[x]` khi đạt, ghi chú lỗi ngay dưới mục đó.

Mỗi mục có: điều kiện, các bước, kết quả mong đợi, và **phần đã kiểm tự động** (để chỉ tập trung vào những gì cần
màn hình: preview, dialog, bấm chuột, osnap, giao diện Copilot). Các lệnh `HVACROOMS`, `HVACLOAD`, `HVACPLACEUNITS`,
`HVACROUTEDRAFT` cũng **chưa từng thử tay** (bản ghi cũ nói đã thử 22/11 là sai, đã sửa 29/11).

## Điều kiện chung

- **CAD:** AutoCAD 2021 trên máy PC (máy PC không có 2023). Khởi động lại AutoCAD trước khi nạp DLL mới (DLL đã
  nạp không thay được). `NETLOAD`:
  `C:\Users\Admin\AI_CAD\cad_addin\bin\x64\Debug\net48\HvacAiCadAddin.dll`
  (build: `dotnet build cad_addin\HvacAiCadAddin.csproj -p:Configuration=Debug -p:Platform=x64 "-p:AcadDir=C:\Program Files\Autodesk\AutoCAD 2021"`).
  Nếu AutoCAD tự nạp add-in qua khoá registry `HKCU\...\Applications\HvacAiCadAddin`, xem khoá đó trỏ tới file nào:
  bản cũ bị khoá sẽ được nạp thay bản mới.
- **Bản vẽ:** chỉ dùng **bản sao** trong một thư mục nháp (ví dụ `C:\scratch\thu-tay\`). Không mở bản trong `CAD\`
  của repo hay bản gốc của bộ bản vẽ thầu (đường dẫn ở `docs/SESSION_HANDOFF.md` mục 1). Bản vẽ dùng:
  - `M1`: bản sao `M-1-07~10 WASTEWATER PIPING SYSTEM LAYOUT.dwg`;
  - `M4`: bản sao `M-4-12~14 VENTILATION DUCTING SYSTEM LAYOUT.dwg`;
  - `TPL`: bản sao `CAD\MEP_DWT_3.dwg` (template, có block ống gió, refnet, layer `EIA_1 ...`);
  - `KT`: bản sao `CAD\P-KT_dieu chinh_2.11.dwg` (mặt bằng kiến trúc cho chuỗi phòng → tải → dàn lạnh).
- **Copilot:** VS Code mở `C:\Users\Admin\AI_CAD`, `Developer: Reload Window`, `MCP: List Servers` → `hvac-cad`
  Running, khung chat ở chế độ Agent. Hướng dẫn dùng: `docs/AI_BRIDGE_GUIDE.md`.
- Mỗi lệnh có ghi bản vẽ: thử thêm **U một lần** (mất đúng bước đó) và **No/Esc** (không ghi gì).

## Lộ trình ngắn đề xuất

Nếu chỉ có một buổi: T1 → T4 → T5 → T6 → T7 → T8 (cầu nối qua Copilot), rồi T11 → T12 → T13 (ba lệnh gốc). Phần
còn lại làm dần theo thứ tự trong file. Chuỗi phòng → tải → dàn lạnh → tuyến qua Copilot (bước 6, 30/11): T35 → T39. Cửa sổ duyệt phòng (palette, giai đoạn P0 và C1
của `docs/SIZING_REVIEW_PLAN.md`, 30/11): T41 (AutoCAD 2023), T42 (ZWCAD 2026), T43 (trọn luồng `HVACROOMS` trên mặt bằng thật), T44 (sửa nháp bằng công cụ CAD); giai đoạn C3: T49-T51 (ZWCAD tự động: T48). Duyệt tải và dàn lạnh `HVACLOADUNITS` (giai đoạn D1, 01/12): T52 (trọn luồng), T53 (cửa sổ và sửa ô), T54 (Cancel, `U`, mở lại). Cầu nối duyệt tải và dàn lạnh qua Copilot (`propose_load_units`, giai đoạn D2, 01/12): T55, T56.

---

## Phần 1. Cầu nối AI (Phase 2 MVP) qua Copilot

Tự động đã có cho cả phần này: `tests\BridgeCoreTests\Acad\run-e2e-real.ps1 -Drawings <thư mục bản vẽ thầu>`
(29/11: **103/103 qua**) chạy đúng luồng của Copilot (server MCP qua stdio, gọi tool thật) trên bản sao M1 và M4
trong `accoreconsole` của AutoCAD 2021, với Yes/No/Cancel giả lập: 1 phiên, 2 phiên (phiên thứ hai giả), chưa chọn
gì → `nothing_selected`, `propose_norm` không map → `needs_map`, lưu map bằng `mep_map`, `propose_norm` Yes (M1: 155
nét gắn tag, 111 đưa về ByLayer, 32 xoá trùng, 17 cắt) và No (không đổi gì), U một lần (về đúng như trước), CAD bận
→ `busy`, `export_boq` Save (10 thiết bị, 4 thép, 5 ống khác; có dòng "WW - ..." và nhóm "Ống cấp thoát nước và ống
khác") và Cancel (không có file), M4: chuẩn hoá rồi `propose_ductline` một mạng EA (4/4 tuyến, 9 ống, 4 phụ kiện, 3
tap) với điểm bấm chậm → `pending` → `cad_result`, rồi BOQ có 11 dòng ống gió theo cỡ; log hai phía. Còn lại cần
người: preview trên màn hình, câu Yes/No do người trả lời, hộp Save thật, bấm chuột/osnap, đường Idle +
`HVACAIRUN` của AutoCAD thật (accoreconsole không có), giao diện và giới hạn thời gian của Copilot.

### T1. `HVACAIBRIDGE` Start / Status / Stop
- [ ] Đạt
- Ghi chú:

- Điều kiện: AutoCAD 2021, DLL mới, mở bản sao `TPL`.
- Các bước:
  1. Gõ `HVACAIBRIDGE` → `Start`.
  2. Xem `%LOCALAPPDATA%\HvacAiCad\bridge\sessions\`: có `<pid>.json`.
  3. `HVACAIBRIDGE` → `Status`; rồi `HVACAIBRIDGE` → `Stop`; xem lại thư mục sessions.
  4. Gõ `HVACAIRUN` bằng tay.
- Mong đợi: Start báo pipe `\\.\pipe\HvacAiCad-<pid>`; Status báo đang chạy, số kết nối, hàng đợi; Stop xoá file
  phiên; `HVACAIRUN` gõ tay không làm gì.
- Tự động: `run-replay.ps1` (208/208) và E2E chạy Start/Status/Stop trong accoreconsole (`_Serve`), file phiên có
  khi chạy và mất sau Stop. Chưa có: AutoCAD thật có cửa sổ.

### T2. `HVACAIBRIDGE` Autostart
- [ ] Đạt
- Ghi chú:

- Các bước: `HVACAIBRIDGE` → `Autostart` → `On`; thoát AutoCAD; mở lại, `NETLOAD` (hoặc để registry tự nạp);
  `HVACAIBRIDGE` → `Status`. Sau đó `Autostart` → `Off`.
- Mong đợi: lần mở lại cầu nối tự chạy, có file phiên; khi thoát AutoCAD file phiên mất (`QuitWillStart`/`Terminate`).
  Thiết lập lưu ở `%APPDATA%\HvacAiCadAddin\HVACAIBRIDGE.settings`.
- Tự động: không có (TestMode không đọc/ghi file thiết lập này).

### T3. Kiểm pipe bằng `bridge_acad_check.py` trên AutoCAD thật
- [ ] Đạt
- Ghi chú:

- Điều kiện: T1 Start đang chạy, có chọn vài đối tượng.
- Các bước (PowerShell ở thư mục repo):
  `venv\Scripts\python.exe -I tests\BridgeCoreTests\Acad\bridge_acad_check.py client C:\scratch\pipecheck --home "$env:LOCALAPPDATA\HvacAiCad" --timeout 60`
- Mong đợi: in dòng `hello` (cad AutoCAD, đúng tên bản vẽ), `cad_selection` (số đối tượng đang chọn, `source`
  pickfirst hoặc implied_cache), `cad_tagged`, `cad_result`. Hai câu trả lời "lỗi" là đúng: `cad_drawing_info` →
  `document_changed` (client hỏi tên bản vẽ của bộ test, `bridge_work.dwg`) và `test_confirm` → `unknown_tool` (chỉ có
  trong TestMode). Kết quả ghi ở `C:\scratch\pipecheck\pipe_replies.jsonl`. Đây là phép thử đường **Idle/timer** của
  AutoCAD thật: mỗi yêu cầu phải được trả lời trong vài giây mà không cần động chuột.
- Tự động: cùng client chạy với `_Serve` trong accoreconsole. Đường Idle thật thì chưa.

### T4. Copilot thấy phiên CAD
- [ ] Đạt
- Ghi chú:

- Các bước: Start cầu nối (T1) trên bản sao `M1`; hỏi Copilot: "Kiểm tra phiên CAD đang chạy và bản vẽ đang mở."
- Mong đợi: Copilot gọi `cad_sessions` (1 phiên, tên `M1`), `cad_drawing_info` (layer, `INSUNITS`). Nếu bật thêm cầu
  nối ở một AutoCAD thứ hai: Copilot phải **hỏi** dùng phiên nào, không tự chọn.
- Tự động: E2E bước 1–2 (1 phiên; 2 phiên với một cầu nối giả: tool không có `session` bị từ chối và liệt kê cả hai pid).

### T5. Chưa chọn gì
- [ ] Đạt
- Ghi chú:

- Các bước: bỏ chọn hết (Esc); hỏi Copilot "Xuất BOQ vùng đang chọn".
- Mong đợi: tool bị từ chối ngay, CAD không hỏi gì, không có bước Undo; Copilot nhắc bằng tiếng Việt: chọn đối tượng
  trong CAD rồi bảo lại. Copilot **không** tự gọi lại.
- Tự động: E2E bước 3 (`export_boq`, `cad_selection` → lời nhắc "Chưa có đối tượng nào được chọn trong AutoCAD...").
  Cần người: Copilot thật có làm theo lời dặn không.

### T6. `propose_norm` trên `M1`
- [ ] Đạt
- Ghi chú:

- Các bước:
  1. Quét chọn vùng ống thoát nước (cả nhãn). Hỏi: "Chuẩn hoá ống trong vùng đang chọn."
  2. Copilot trình bày bảng layer → hệ thống (`needs_map`). Xác nhận, đặt tên map: "lưu map M1-thoat-nuoc rồi chuẩn hoá".
  3. Xem preview màu trong CAD (xanh lá chuyển layer, cyan gắn tag, đỏ xoá trùng, tím reset màu/nét, xám không có cỡ,
     vòng vàng chỗ hở). Bấm **Yes**.
  4. Gõ `U` một lần. Chọn lại, bảo Copilot "chuẩn hoá theo map M1-thoat-nuoc", lần này bấm **No**.
- Mong đợi: lần 1 bản vẽ không đổi; map lưu ở `%LOCALAPPDATA%\HvacAiCad\mep_maps\M1-thoat-nuoc.json`; Yes ghi đúng
  như preview, Copilot báo số đếm; U một lần trả về đúng như trước; No không ghi gì và Copilot không tự gọi lại.
- Tự động: E2E bước 4–8, 10, 11 (số đếm ở đầu phần 1). Cần người: preview có khớp với kết quả không, câu hỏi Yes/No
  (đã biết: AutoCAD hiện `[Yes/No] <Yes>` hai lần), dialog không hiện.

### T7. `propose_ductline` trên `M4`
- [ ] Đạt
- Ghi chú:

- Các bước:
  1. Chuẩn hoá trước như T6 với map `M-HVAC-DUCT-EA → EA`, `M-HVAC-DUCT-SA → SA` (bấm Yes).
  2. Quét chọn **một** mạng EA. Hỏi: "Vẽ ống gió cho mạng đang chọn, cỡ mặc định 300x300."
  3. CAD hỏi `Pick the start of the network (the fan / AHU end)`: bấm đầu quạt bằng chuột (thử cả có osnap Endpoint).
  4. Xem preview, bấm Yes. Thử lại một lần và bấm **Esc** ở câu hỏi bấm điểm.
- Mong đợi: block `REC_`/`Round D` + cút, côn, tap trên layer `EIA_1 EXHAUST AIR`; Copilot báo số tuyến vẽ/lỗi; Esc ở
  bước bấm điểm → `answer: esc`, không vẽ gì.
- Tự động: E2E bước 13–14 (điểm gõ trong script, không phải chuột). Cần người: bấm chuột, osnap, preview, Esc thật.

### T8. `export_boq` với hộp Save thật
- [ ] Đạt
- Ghi chú:

- Các bước: chọn vùng của T6 hoặc T7; "Xuất BOQ vùng này, hệ số dự phòng 1,05". Trong hộp Save chọn thư mục và tên.
  Làm lại với **cùng tên** (hộp Save phải hỏi ghi đè). Làm lần ba và bấm **Cancel**. Thử thêm: mở file trong Excel rồi
  xuất đè lên nó.
- Mong đợi: file `.xml` mở được trong Excel, ô F6 = 1,05; Copilot báo tên file và số dòng theo nhóm; Cancel → Copilot
  nhận `cancelled`, không có file; file đang mở trong Excel → `failed` kèm lời nhắc đóng Excel. Bản vẽ không đổi.
- Tự động: E2E bước 8, 12, 15 (trong TestMode đường dẫn lấy từ thư mục test thay cho hộp Save). Cần người: hộp Save
  thật, hỏi ghi đè, Excel.

### T9. Gõ lệnh khác khi AI đang chờ, và trả lời chậm
- [ ] Đạt
- Ghi chú:

- Các bước:
  1. Khi Copilot đang chờ preview (T6), **không** trả lời mà gõ một lệnh khác (ví dụ `LINE`), Esc, rồi xem Copilot.
  2. Gọi một tool trong lúc đang ở giữa lệnh `LINE`: tool chờ, quá 120 s thì `busy`.
  3. Để preview mở hơn 240 s rồi mới bấm Yes: Copilot nhận `pending`; bảo "đọc kết quả" → `cad_result`.
  4. Ghi lại Copilot có tự ngắt tool call trước 240 s không (giới hạn thời gian thật của VS Code chưa đo).
- Mong đợi: không có gì bị ghi hai lần; `busy`/`pending` có lời nhắc tiếng Việt; `cad_result` trả kết quả cuối.
- Tự động: E2E bước 9 (`busy` khi CAD bận một vòng LISP 12 s) và 14 (`pending` → `cad_result`). Cần người: lệnh gõ chen
  thật (đường "HVACAIRUN không chạy trong 5 s"), Copilot thật.

### T10. Log
- [ ] Đạt
- Ghi chú:

- Các bước: sau T4–T9 mở `%LOCALAPPDATA%\HvacAiCad\bridge\log\<ngày>.jsonl` và `%LOCALAPPDATA%\HvacAiCad\work\bridge.jsonl`.
- Mong đợi: mỗi yêu cầu một dòng, có tool, tham số (không có hình học), thời lượng, trạng thái và câu trả lời
  yes/no/esc/saved/cancelled.
- Tự động: E2E phần "log" (cả hai file).

---

## Phần 1b. Cầu nối AI bước 6: phòng → tải → dàn lạnh → tuyến nháp (30/11)

Người dùng cho làm bước 6 ngày 30/11 khi **chưa thử tay MVP** (phần 1). Làm phần 1 trước. Hướng dẫn: `docs/AI_BRIDGE_GUIDE.md`
mục 3.5. Tự động đã có: scripted `rooms`, `load`, `units`, `routedraft` (lệnh gốc: dump giống từng byte trước và sau khi tách
logic) và `bridge_rooms`, `bridge_loads`, `bridge_units`, `bridge_routes` (dump của cầu nối giống hệt dump lệnh gốc với cùng
thiết lập); `run-replay.ps1` (từ chối khi chưa chọn, args sai, snapshot thiếu, không có shaft; `propose_units` + `propose_routes`
với điểm bấm gõ trong script; qua pipe thật: `propose_rooms` needs_wall_layers rồi Yes, `propose_loads` không có phòng);
`run-e2e-real.ps1` chuỗi `rooms_chain` trên bản sao `KT` tầng 9 (layer tường do test chọn: aH-Wall, Cot, VACH KINH, A-Tuong,
Net cat, A-Netthay) với `U` cuối. Cần người: preview trên màn hình, câu Yes/No do người trả lời, bấm điểm đích bằng chuột/osnap,
đường Idle + `HVACAIRUN`, Copilot thật, và **chất lượng phòng trên bản vẽ thật** (tìm phòng trên `KT` còn thô).

### T35. `propose_rooms` trên `KT`
- [ ] Đạt
- Ghi chú:

- Các bước: mở bản sao `KT`, quét chọn (crossing) một mặt bằng. Hỏi Copilot "Tìm phòng trong vùng đang chọn". Xem danh sách
  layer và gợi ý; trả lời các layer tường của bạn. Xem preview, bấm Yes; gõ `U` một lần; làm lại, bấm No.
- Mong đợi: lần đầu `needs_wall_layers`, bản vẽ không đổi; gợi ý giống dialog `HVACROOMS` (layer đã tick lần trước nếu có);
  CAD không bị treo khi `arch_rooms.py` chạy (Python chạy trong MCP server); preview xanh lá / tím; Yes ghi `HVAC-ROOM` và nhãn;
  U một lần mất hết phòng của lần đó; No không ghi gì. Giá trị nhớ của dialog `HVACROOMS` không đổi.
- Tự động: scripted `bridge_rooms`, replay qua pipe, E2E bước 16. Cần người: preview, layer tường thật của bạn, độ đúng của phòng.

### T36. `propose_loads`
- [ ] Đạt
- Ghi chú:

- Các bước: chọn các phòng của T35; "Tính tải lạnh các phòng đang chọn"; rồi thử "phòng R3 là phòng họp, W/m2 phòng ngủ 160".
- Mong đợi: Copilot nói rõ W/m2 là **giá trị tạm**; CAD in bảng tải trên dòng lệnh, preview "loại kW" ở giữa phòng; Yes ghi
  `HVACAI_LOAD`, dòng kW trên nhãn, `<bản vẽ>_HVACLOAD.csv` cạnh bản sao; `heat_load_table.json` không đổi; hệ số an toàn
  mặc định = hệ số nhớ của dialog `HVACLOAD`.
- Tự động: scripted `bridge_loads`, E2E bước 17. Cần người: bảng trên dòng lệnh dễ đọc không, preview.

### T37. `propose_units`
- [ ] Đạt
- Ghi chú:

- Các bước: vẫn chọn các phòng; "Đặt dàn cassette, tối đa 14 kW một dàn". Thử thêm một phòng chưa có tải trong vùng chọn.
- Mong đợi: preview khung dàn (đỏ nếu không đủ chỗ); Yes chèn block template; phòng chưa có tải được Copilot nêu; chạy lại thì
  dàn cũ của cùng phòng bị thay.
- Tự động: scripted `bridge_units`, replay x-units, E2E bước 17. Cần người: preview, vị trí dàn có hợp lý không.

### T38. `propose_routes` (bấm điểm đích thật)
- [ ] Đạt
- Ghi chú:

- Các bước: chọn các dàn của T37; "Vẽ tuyến nháp gas và nước ngưng về điểm tôi bấm" → bấm điểm trong CAD (thử osnap); làm lại
  và gõ `Shaft` ở dấu nhắc; làm lại với "về hộp kỹ thuật gần nhất" (`target="shaft"`); bấm Esc ở dấu nhắc điểm.
- Mong đợi: dấu nhắc `Pick the riser or outdoor-unit connection point or [Shaft]`; Esc → `answer: esc`, không ghi gì; preview
  các cây ống; Yes ghi `HVAC-DRAFT-*`; Copilot nói vị trí cổng ống là **giả định** và chỉ lệnh làm sạch tiếp theo. Kiểm
  `HVACREFRIG` trên tuyến nháp với gốc Copilot báo.
- Tự động: scripted `bridge_routes` (shaft), replay x-routes (điểm gõ trong script), E2E bước 18. Cần người: bấm chuột/osnap,
  Esc thật, preview, cổng ống trên dàn thật.

### T39. U từng bước, và bốn lệnh gốc sau khi tách logic
- [ ] Đạt
- Ghi chú:

- Các bước: sau T35–T38 gõ `U` bốn lần, mỗi lần xem đúng một bước mất. Rồi gõ trực tiếp `HVACROOMS`, `HVACLOAD`,
  `HVACPLACEUNITS`, `HVACROUTEDRAFT` (T25–T27, T29) và xem dialog mở với giá trị nhớ như trước 30/11.
- Mong đợi: mỗi đề xuất là một nhóm Undo; các lệnh gốc chạy như cũ (cùng dialog, cùng dấu nhắc, cùng kết quả).
- Tự động: E2E bước 19 (U sau tuyến nháp), scripted 4 lệnh gốc (dump giống từng byte trước và sau khi tách). Cần người:
  dialog thật và giá trị nhớ thật (test mode không đọc `%APPDATA%`).

---

## Phần 2. `HVACNORM`, `HVACDUCTLINE`, `HVACQTO` gõ trực tiếp (và kiểm lại sau khi tách logic 29/11)

Ngày 29/11 (Phase 2 bước 1) phần logic của ba lệnh được tách khỏi giao diện để cầu nối dùng chung. Hành vi phải như
cũ. Tự động đã có: scripted (`ductline`, `qto`: dump giống từng byte với trước khi tách), `NormCoreTests/Acad` 37/37
(planner + writer của `HVACNORM` và `HVACDUCTLINE` trên bản vẽ trống), `-RealDwg` trên bản sao M1/M4 (không giao
diện). Chưa có tự động: dialog của `HVACNORM` (map), preview, bấm điểm, hộp Save.

### T11. `HVACNORM` trên `M1`
- [ ] Đạt
- Ghi chú:

- Các bước: quét chọn vùng ống thoát nước, gõ `HVACNORM`. Trong dialog: xem đề xuất layer → mã hệ, đặt tên map, chọn
  mức tin cậy thấp nhất, các sửa chữa; OK. Xem preview màu, bấm Yes. Gõ `U` một lần. Chạy lại, bấm No.
- Mong đợi: như T6 (cùng planner/writer). Ống trùng vật liệu BOQ sang layer `EIA_1` có sẵn (nạp từ template), ống khác
  vật liệu chỉ gắn tag; không tạo layer mới; U một lần về như cũ; map nhớ ở `%LOCALAPPDATA%\HvacAiCad\mep_maps`.
- Tự động: planner/writer (xem đầu phần 2). Cần người: dialog, preview, chạy lại khi đổi map.

### T12. `HVACDUCTLINE` trên `M4`
- [ ] Đạt
- Ghi chú:

- Các bước: sau T11 trên `M4` (map EA/SA), chọn một mạng EA, gõ `HVACDUCTLINE`, xem dialog (cỡ mặc định, layer, dung sai
  hàn, xoá nét đơn), bấm đầu quạt, xem preview, Yes. Thử một mạng có tuyến quá ngắn (tuyến đỏ phải giữ nét đơn).
- Mong đợi: block và phụ kiện đúng cỡ theo tag; nét đơn giữ lại và bỏ tag (không bị `HVACQTO` đếm hai lần); tuyến lỗi
  báo lý do.
- Tự động: scripted `ductline`, `bridge_ductline`; `-RealDwg -Duct` trên M4 (89/89 tuyến). Cần người: dialog, bấm chuột,
  preview.

### T13. `HVACQTO` phần mở rộng 23/11
- [ ] Đạt
- Ghi chú:

- Các bước: trên `M1` sau T11 và `M4` sau T12, chọn vùng, `HVACQTO`. Trong dialog thử thêm ống đứng (shaft) loại PPR,
  HDPE, uPVC thoát nước. Lưu file, mở trong Excel.
- Mong đợi: nhóm "Ống cấp thoát nước và ống khác" có dòng "`<mã hệ> - <mô tả>`" (PPR PN10/PN20, HDPE PE100 PN10,
  uPVC Class 2...: tên đề xuất, cần người dùng duyệt, xem handoff 4.1 mục 8); ống gió nét đơn đã tag được tính như ống
  gió; block ống gió vẽ ở T12 được tính theo cỡ; công thức và hệ số F6 đúng.
- Tự động: `HvacQtoCoreTests` (19 311), scripted `qto`, `bridge_qto` (workbook giống từng dòng với `HVACQTO`). Cần người:
  dialog, hộp Save, Excel.

### T14. Kiểm lại sau khi tách logic (giá trị nhớ của dialog)
- [ ] Đạt
- Ghi chú:

- Các bước: chạy `HVACNORM`, `HVACDUCTLINE`, `HVACQTO` mỗi lệnh hai lần, đổi vài giá trị trong dialog ở lần đầu.
  Sau đó chạy một tool cầu nối tương ứng (T6–T8) với giá trị khác, rồi mở lại dialog của lệnh.
- Mong đợi: lần hai dialog nhớ giá trị lần đầu; tool cầu nối **không** đổi giá trị nhớ (quyết định 29/11, câu 5).
- Tự động: TestMode bỏ qua file thiết lập, nên phần nhớ giá trị chỉ thử tay được.

### T64. `HVACQTO`: xóa dòng ống đứng trong trục kỹ thuật (sửa 01/12; AutoCAD và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: dialog `HVACQTO` còn nhớ vài dòng ống đứng cũ (dòng `shaft=` trong
  `%APPDATA%\HvacAiCadAddin\HVACQTO.settings`); nếu chưa có, thêm 3 dòng rồi OK một lần.
- Các bước và mong đợi:
  1. `HVACQTO`, bấm một ô chữ (Kích thước / Chiều cao) hoặc ô đầu dòng bên trái: cả dòng được chọn, không vào sửa ô;
     nhấn Delete: dòng mất. Gõ chữ hoặc F2 / bấm đúp vẫn sửa ô; bấm một lần vào "Loại ống" mở danh sách.
  2. Chọn một dòng (hoặc Shift chọn nhiều dòng), bấm "Xóa dòng": các dòng đó mất; dòng trống cuối (dòng thêm mới) không bị xóa.
  3. Bấm "Không có ống đứng": bảng trống. OK, lưu workbook.
  4. Chạy lại `HVACQTO`: bảng ống đứng trống (file thiết lập không còn dòng `shaft=`). Workbook không có dòng ống trục
     kỹ thuật nào; các dòng khác như trước.
- Tự động: `HvacQtoCoreTests` (19 311; lõi không đổi). Cần người: dialog, bàn phím, chuột. ZWCAD: build lại
  trên máy Admin.

### T15. Phase 1 trong Copilot (`mep_map`, các tool DXF, prompt `hvac_assistant`)
- [ ] Đạt
- Ghi chú:

- Các bước: trong Copilot chọn prompt `hvac_assistant` (gõ `/` trong khung chat). Hỏi: "liệt kê bản vẽ, cho tôi các mặt
  bằng của P-KT, thống kê layer tầng 9 và gợi ý layer tường, rồi tìm phòng và tính tải lạnh". Rồi: "map layer ống của
  bản vẽ M-1-07 và lưu map". (Bản vẽ phải nằm trong `drawing_dirs` của `aitools_config.json`.)
- Mong đợi: Copilot gọi `list_drawings`, `drawing_overview`, `layer_profile`, `render_region` (có ảnh nếu chế độ riêng tư
  cho phép), `find_rooms`, `cooling_load` (nói rõ W/m² là giá trị tạm), `mep_map` (đề xuất → xác nhận → lưu). Tiến độ
  hiện khi đổi DWG.
- Tự động: `tests/test_aitools.py`, `tests/test_bridge.py` (vòng stdio thật, 99 test Python). Cần người: Copilot thật
  (chọn tool, đọc ảnh, giới hạn của bản Free).

---

## Phần 3. Các lệnh cũ hơn (từ `HVACPIPESIZE`, theo thứ tự làm)

Đã kiểm tự động chung: core test (`tests\run-core-tests.ps1`, 92 439 qua ngày 29/11), scripted 16 tình huống trên
AutoCAD 2021 (106/106: `stretch_*` ×4, `duct_elbow`, `align_edge`, `align_merge`, `pipesize`, `refrig`, `drain`,
`powerwire`, `ctrlwire`, `qto`, `ductline`, `bridge_*`), writer headless (`DuctAcadTests`, `UnitCoreTests/Acad`,
`OduRiserCoreTests/Acad`). Scripted gõ toạ độ và dialog tự bấm OK với giá trị mặc định, nên **preview với chuột,
dialog, osnap và các lựa chọn khác mặc định** đều phải thử tay.

### T16. `HVACPIPESIZE` (19/11)
- [ ] Đạt
- Ghi chú:

- Điều kiện: bản sao `TPL`, vẽ vài tuyến LINE/LWPOLYLINE có chữ T và đổi layer.
- Các bước: `HVACPIPESIZE`, bấm một đoạn; xem tuyến được tô sáng (qua góc, dừng ở T và chỗ đổi layer); chọn loại và cỡ
  ống trong dialog; OK. Thử lựa chọn `Weld`. Thử bấm một tuyến đã ở đúng layer.
- Mong đợi: tuyến sang layer cỡ ống của template, cắt đúng chỗ (`GetSplitCurves`); tuyến đã đúng layer thì bỏ qua.
- Tự động: scripted `pipesize`, `PipeCoreTests`.

### T17. `HVACREFRIG` làm sạch + refnet (19–20/11)
- [ ] Đạt
- Ghi chú:

- Các bước: vẽ mạng ga thô (đường xiên, gấp khúc, nút gần nhau) nối các dàn lạnh; `HVACREFRIG`, chọn mạng, bấm điểm gốc
  (dàn nóng); xem dialog thiết lập (quy tắc refnet R1–R3, khoảng lùi), preview, cảnh báo quy tắc; Yes.
- Mong đợi: mạng vuông góc, đầu ống không xê dịch, refnet `Branch Connection (1)` lùi khỏi nút T đúng thiết lập.
- Tự động: scripted `refrig`, `PipeCoreTests`.

### T18. `HVACREFRIG` sizing Daikin VRV IV (20/11)
- [ ] Đạt
- Ghi chú:

- Các bước: như T17 với "Size pipes" bật; dàn lạnh có công suất ở tên block (`FCU-CAS-x kW`) hoặc nhãn
  `HVAC-NAME OF EQUIPMENTS`. Trong `SizingForm`: xem cỡ từng đoạn, sửa tay một cỡ (dấu bút), "Clear sizes set by hand";
  Apply. Thử Cancel.
- Mong đợi: mỗi đoạn trên layer `EIA_1 RP ...`, nhãn `%%C<gas>/<liquid>` cao 150 mm, xdata công suất; Cancel không ghi gì;
  dàn thiếu công suất thì nút Apply bị khoá.
- Tự động: scripted `refrig` (dialog mặc định), `RefrigSizingCore` trong `PipeCoreTests`.

### T19. `HVACDRAIN` (20/11)
- [ ] Đạt
- Ghi chú:

- Các bước: vẽ mạng nước ngưng thô nối các dàn lạnh; `HVACDRAIN`, bấm điểm xả; dialog thiết lập (độ dốc), `SizingForm`; Apply.
- Mong đợi: cút 90° và T vuông được cắt bằng đoạn 45° dài 300 mm (nhánh vào sau T theo chiều chảy); cỡ D27 cho một dàn,
  D34…D110 theo tổng kW và độ dốc, không nhỏ dần về phía điểm xả; layer `EIA_1 Pipe condensated DN<n>`, nhãn `D<cỡ>-<dốc>%`.
- Tự động: scripted `drain`, `PipeCoreTests`.

### T20. `HVACPOWERWIRE` (20/11)
- [ ] Đạt
- Ghi chú:

- Các bước: vẽ trục + nhánh thô tới các dàn; `HVACPOWERWIRE`, bấm đầu nguồn; dialog (layer SUPPLY/SIGNAL, chữ cáp); Yes.
- Mong đợi: mỗi chỗ rẽ thành móc (xuống dàn, xiên 45° 300 mm, lên lại trục) theo thứ tự nối tiếp; dàn cuối chỉ có chân
  xuống; chỗ không đủ chỗ thì chân thẳng có khoanh tròn và cảnh báo; chữ `2x1.5 MM2` cạnh chân lên.
- Tự động: scripted `powerwire`, `PipeCoreTests`.

### T21. `HVACCTRLWIRE` (20/11)
- [ ] Đạt
- Ghi chú:

- Các bước: một thermostat, nhiều dàn, một tuyến mẫu LINE/LWPOLYLINE; `HVACCTRLWIRE`, chọn tuyến mẫu và các dàn; Yes.
- Mong đợi: mỗi dàn một dây trên `EIA_5 CONTROL WIRE`, song song tuyến mẫu cách k × 150 mm, không cắt nhau, rẽ vuông góc
  ở điểm gần cổng dàn; tuyến có cung bị từ chối.
- Tự động: scripted `ctrlwire`, `PipeCoreTests`.

### T22. `HVACDUCT` (19/11, mới thử một phần)
- [ ] Đạt
- Ghi chú:

- Điều kiện: bản sao `TPL`.
- Các bước: `HVACDUCT`, chọn cỡ/layer trong dialog, vẽ nhiều điểm (`Next point or [Size/Undo] <length>:`): đổi hướng (cút),
  đổi cỡ giữa chừng (côn), `Undo`; nối tiếp từ đầu một ống có sẵn; rẽ nhánh từ thành ống (tap); dùng cỡ chưa có trong
  template (block được tạo từ bản gốc).
- Mong đợi: preview theo chuột (`PointMonitor`), block `REC_WxH`/`Round D` trên layer hệ thống, `Distance3` trừ phần phụ
  kiện, phụ kiện là polyline có xdata `HVACAI_FITTING`.
- Tự động: scripted `duct_elbow`, `DuctCoreTests`, `DuctAcadTests`.

### T23. `HVACDUCTALIGN` (19/11, mới thử một phần)
- [ ] Đạt
- Ghi chú:

- Các bước: bấm cạnh tham chiếu (cạnh ống hoặc nét thường), rồi một cạnh ống song song; thử `Multiple`; hai ống đồng trục
  đối đầu cùng cỡ / khác cỡ; đầu ống vuông góc thành ống khác.
- Mong đợi: ống dời cho thẳng hàng; ống đồng trục nối không hỏi (gộp, đổi cỡ hoặc côn lệch tâm); đầu vuông góc thành tap.
- Tự động: scripted `align_edge`, `align_merge`, `DuctAcadTests`.

### T24. `HVACSTRETCH` nghiệm thu đầy đủ
- [ ] Đạt
- Ghi chú:

- Điều kiện: bản sao `TPL` (block ống gió động, có block lật X = −1).
- Các bước: crossing/window kéo chuột, polygon (`CP`/`WP`), chọn nhiều lần, Shift bỏ chọn; ống ngang, dọc, xoay, lật;
  kéo từng đầu riêng; chọn trọn block; chọn lẫn nét thường và block động; Esc giữa chừng; điểm thứ hai gõ toạ độ và bấm chuột.
- Mong đợi: nét thường do STRETCH gốc xử lý; block động đổi `Distance3`, đầu không chọn đứng yên; block chọn trọn thì dời
  nguyên; Esc trả lại như cũ. Block không ăn: kiểm trong Block Editor có Linear parameter + Stretch Action.
- Tự động: scripted `stretch_*` ×4 (điểm gõ). Theo handoff, ngày 28/11 đã thử trên ZWCAD; trên AutoCAD chưa nghiệm thu
  đủ danh sách này.

### T25. `HVACROOMS` (21/11, chưa từng thử tay; từ 30/11 mặc định qua cửa sổ duyệt, xem T41-T44)
- [ ] Đạt
- Ghi chú:

- Điều kiện: bản sao `KT`; `venv` có ezdxf/shapely.
- Các bước: quét chọn một mặt bằng; `HVACROOMS`; tick layer tường/cột/kính/cửa (xem gợi ý theo tên); chọn "Quick: preview and Yes/No"
  trong dialog (luồng cũ; luồng mặc định mới là cửa sổ duyệt, thử ở T43); OK; chờ Python; xem preview; Yes. Vẽ một nét trên
  `HVAC-ROOM-SPLIT` chia một không gian mở, chạy lại.
- Mong đợi: polyline kín trên `HVAC-ROOM`, trục kỹ thuật màu 6, MText "tên / diện tích m²" trên `HVAC-ROOM-TEXT`; chạy lại
  thì phòng cũ trong vùng bị thay; lần sau dialog nhớ layer.
- Tự động: `RoomsCoreTests`, `tests/test_arch_rooms.py`, pipeline đã chạy headless trong accoreconsole 2024. Cần người:
  dialog, preview, độ đúng của phòng trên bản vẽ thật.

### T26. `HVACLOAD` (21/11, chưa từng thử tay)
- [ ] Đạt
- Ghi chú:

- Các bước: sau T25, chọn các phòng, `HVACLOAD`; trong bảng đổi loại một phòng và W/m² một loại (thử cả "lưu vào bảng");
  OK; Yes.
- Mong đợi: nhãn phòng thêm dòng "x.x kW"; xdata `HVACAI_LOAD`; file `<bản vẽ>_HVACLOAD.csv`; WC/kho/kỹ thuật/thang/ban công/
  trục không tính lạnh; W/m² là giá trị tạm cho tới khi có bảng của người dùng.
- Tự động: `LoadCoreTests`, `tests` Python của `heat_load.py`.

### T27. `HVACPLACEUNITS` (21/11, chưa từng thử tay)
- [ ] Đạt
- Ghi chú:

- Các bước: sau T26, chọn phòng, `HVACPLACEUNITS`; dialog (kW tối đa 16, số dàn tối đa 6, khoảng hở 600/300 mm); preview; Yes.
  Chạy lại trên cùng phòng.
- Mong đợi: cassette `FCU-CAS-<kW> kW` trên `EIA_1 MECHANICAL EQUIPMENT`, nằm trong phòng, xoay theo tường chính; tag
  `HVACAI_PLACED`; chạy lại thì thay dàn cũ của phòng đó.
- Tự động: `UnitCoreTests`, `UnitCoreTests/Acad` (writer). Cần người: dialog, preview, vị trí trên bản vẽ thật.

### T28. `HVACPLACEODU` (22/11)
- [ ] Đạt
- Ghi chú:

- Các bước: chọn các dàn lạnh của một hệ; `HVACPLACEODU`; xem HP đề xuất (tỉ lệ 50–130%), bấm điểm đặt (thử `Rotate90`);
  chạy lại với `Replace`. Thử tổng index > 1500 (60 HP).
- Mong đợi: block `ODU-n HP` (chỉ HP chẵn 6-60; trên 24 HP là cụm 2-3 module, xem T131) và nhãn; xdata `HVACAI_ODU`; trên 60 HP chỉ in
  đề xuất chia hệ.
- Tự động: `OduRiserCoreTests`, `OduRiserCoreTests/Acad`.

### T29. `HVACROUTEDRAFT` bản cổng dàn + hành lang (22/11)
- [ ] Đạt
- Ghi chú:

- Các bước: sau T27 (có phòng và tải), chọn dàn, `HVACROUTEDRAFT`; chế độ "corridor"; đích `[Shaft]` và đích bấm điểm; loại
  ga / nước ngưng / điện. Xem nét thô, rồi chạy `HVACREFRIG`/`HVACDRAIN`/`HVACPOWERWIRE` trên đó.
- Mong đợi: cây vuông góc trên `HVAC-DRAFT-*`, đi theo hành lang, lá kết thúc ở cổng dàn (cổng ga (475, −300), nước ngưng
  (475, −650) là GIẢ ĐỊNH, cần đối chiếu block thật), không có nút 4 nhánh, các điểm rẽ cách nhau ~2 m.
- Tự động: `RouteCoreTests` (45 978, kể cả đầu ra qua `RefrigCleaner`). Cần người: dialog, kết quả trên bản vẽ thật.

### T76. `HVACROUTEDRAFT`: nút "Pick ports from a unit..." bấm cổng nối của một model dàn (03/12)
- [ ] Đạt
- Ghi chú:

- Điều kiện: bản sao `TPL` hoặc bản vẽ của T27; vài block dàn lạnh: một dàn xoay (ví dụ 37° hoặc 90°), một dàn lật (MIRROR, scale X = −1), một dàn thường cùng model.
- Các bước và mong đợi:
  1. Chọn các dàn, `HVACROUTEDRAFT`, sửa thử một ô trong bảng cổng rồi bấm "Pick ports from a unit...": dialog đóng; dòng lệnh hỏi "Select an indoor unit block" (chọn nét không phải block thì báo "Not a block.").
  2. Chọn dàn XOAY, bấm cổng ga (osnap vào điểm nối trên block), rồi bấm một điểm theo hướng ống đi ra (đường nét đứt từ cổng); bấm cổng nước ngưng và hướng của nó. Dòng lệnh in tọa độ trong hệ block và hướng (+X / −X / +Y / −Y), báo "Port rule added for ..."; dialog mở lại, có dòng mới mang ĐÚNG tên block, ô đã sửa ở bước 1 vẫn còn.
  3. Lặp lại với dàn LẬT cùng model: dòng đó được thay ("replaced"), không thêm dòng; tọa độ và hướng giống bước 2 (trong hệ block).
  4. Lần bấm khác: hướng ga trả lời Enter → hướng trống; cổng nước ngưng trả lời Enter → cùng điểm và hướng với cổng ga.
  5. Esc ở bất kỳ câu hỏi nào: báo "Port pick cancelled", bảng không đổi, dialog mở lại.
  6. OK, chọn đích: lá của nét nháp ga / nước ngưng chạm ĐÚNG điểm đã bấm trên cả dàn xoay, dàn lật và dàn thường cùng model; model khác vẫn theo dòng `FCU-CAS`. Chạy lại lệnh: dòng mới vẫn còn (đã lưu khi OK); Cancel sau khi bấm cổng thì không lưu.
- Tự động: `RouteCoreTests` (đổi tọa độ thế giới → block và ngược lại khi xoay 0/37/90°, scale 1/2, lật X/Y, bốn hướng, hướng chéo, thay / thêm dòng, tên đúng thắng `FCU-CAS`); kịch bản `routedraft`, `bridge_routes` không đổi. Cần người: nút, các câu hỏi bấm điểm, osnap, dialog mở lại. ZWCAD: chưa build / thử (máy PC không có ZWCAD).

### T77. AI `propose_routes` với `pick_ports="missing"`: người dùng bấm cổng của model chưa có quy tắc (03/12)
- [ ] Đạt
- Ghi chú:

- Điều kiện: `HVACAIBRIDGE` Start, AI host (Claude Code / Copilot) nối với `hvac-cad`; bản vẽ có HAI model dàn lạnh: một model `FCU-CAS-...` (có quy tắc mặc định `FCU-CAS`) và một model KHÔNG khớp quy tắc nào (ví dụ block `IU-WALL...` hoặc một block tự đặt tên), mỗi model vài dàn; nhớ các dòng cổng hiện có trong dialog `HVACROUTEDRAFT`.
- Các bước và mong đợi:
  1. Chọn tất cả các dàn trong CAD, nhờ AI gọi `propose_routes(target="pick", pick_ports="missing")`. Dòng lệnh in "Ports of <tên model không có quy tắc>:", MỘT dàn của model đó được tô sáng (các dàn khác không sáng), hỏi cổng ga / hướng / cổng nước ngưng / hướng như T76; KHÔNG hỏi gì cho model `FCU-CAS`.
  2. Bấm xong: báo "Port rule ... saved"; sau đó mới hỏi điểm đích, rồi preview + Yes/No. Trả lời **No**: không vẽ gì; mở `HVACROUTEDRAFT` → bảng cổng CÓ dòng mới mang đúng tên block (đã lưu dù trả lời No), các thiết lập AI truyền (ví dụ kinds / mode) KHÔNG bị lưu thay dialog.
  3. Kết quả AI: `ports` có một mục cho mỗi model: model vừa bấm `source = picked` với `refrig` / `drain` = [x, y, hướng] trong hệ block; model cassette `source = rule`, `pattern = FCU-CAS`. Gọi lại với `pick_ports="missing"`: không hỏi gì nữa, model đó giờ là `rule`.
  4. Gọi `pick_ports="all"` và bấm **Esc** ở model đầu: model đó bị bỏ qua (giữ quy tắc cũ, hoặc `source = insertion` nếu không có quy tắc), model kế vẫn được hỏi; dàn được tô sáng tắt sáng sau mỗi model.
  5. `port_mode="insertion"` + `pick_ports="all"`: không hỏi cổng, kết quả có `pick_ports_note` (bị bỏ qua), mọi mục `source = insertion`.
- Tự động: `BridgeCoreTests` (giá trị none / missing / all, giá trị sai bị từ chối), `tests.test_bridge` (truyền tham số, `ports`), kịch bản `bridge_routes` (pick_ports missing khi mọi model đã có quy tắc: không hỏi, `ports` = rule). Cần người: tô sáng, các câu hỏi bấm điểm, lưu quy tắc, Esc. ZWCAD: chưa build / thử (máy PC không có ZWCAD).

### T30. `HVACRISER` (22/11)
- [ ] Đạt
- Ghi chú:

- Các bước: nhiều tầng; với từng tầng (xa dàn nóng nhất trước) chọn dàn của tầng, bấm điểm ống đứng hoặc `[Shaft]`, đặt tên;
  rồi bấm dàn nóng hoặc gõ HP. Chạy lại cùng tên ống đứng.
- Mong đợi: vòng tròn + MText trên `HVAC-RISER` mỗi tầng, bảng tổng hợp (Table), cỡ theo index cộng dồn, hỏi tăng cỡ khi
  chiều dài tương đương ~90 m (tầng cao 3600 mm giả định); chạy lại thì thay.
- Tự động: `OduRiserCoreTests`, `OduRiserCoreTests/Acad`.

---

## Phần 4. ZWCAD 2026 (máy Admin; máy PC không có ZWCAD)

### T31. Build và test tự động trên ZWCAD
- [ ] Đạt
- Ghi chú:

- Các bước: `git pull`; `dotnet build cad_addin\HvacAiCadAddin.Zw.csproj -p:Configuration=Debug -p:Platform=x64`;
  `powershell -File tests\run-core-tests.ps1 -Only Bridge`; `powershell -File tests\Zw\run-zw-tests.ps1 -Suite all`.
- Mong đợi: build 0 lỗi 0 cảnh báo (mọi file mới của Phase 2 tự đổi namespace qua `ZwMap.targets`, không có `#if ZWCAD`);
  suite scripted có thêm 3 tình huống `ductline`, `bridge_ductline`, `bridge_qto` (29/11) và 8 tình huống của bước 6 (30/11,
  xem T40); chỉ 9 lỗi đã biết của `stretch_*`.
- Tự động: đây chính là phần tự động. **30/11 (máy Admin): build 0 lỗi 0 cảnh báo; `run-zw-tests.ps1 -Suite all` 1 077 qua, 0 lỗi (scripted
  24 tình huống: 146 qua + đúng 9 lỗi đã biết của `stretch_*`; có thêm suite `bridge` 301).** Mới nhất, sau giai đoạn C2 (30/11, máy Admin):
  **1 313 qua, 0 lỗi** (smoke 16, duct 516, unit 28, oduriser 33, norm 37, scripted 200 trên 31 tình huống, bridge 359, palette 62,
  palette-form 62). Chạy lại ở máy Admin sau khi gỡ khoá tự nạp
  (`register-zwcad.ps1 -Unregister`), rồi đăng ký lại.

### T32. Cầu nối AI trên ZWCAD
- [ ] Đạt
- Ghi chú:

- Các bước: như T1, T3–T9 nhưng trong ZWCAD (`NETLOAD` `cad_addin\bin\Zw\Debug\net48\HvacAiCadAddin.dll`). Thêm: bật cầu
  nối ở cả AutoCAD và ZWCAD, Copilot phải hỏi phiên.
- Mong đợi: như AutoCAD. Điểm rủi ro: `SendStringToExecute("_.HVACAIRUN ")` (khi chạy script ZWCAD từng bỏ dấu xuống dòng
  đầu), `Application.Idle`, `CMDACTIVE`, `Editor.IsQuiescent`, `LockDocument`, `SelectImplied` ngoài lệnh. Nếu đề xuất báo
  "HVACAIRUN did not start within 5 s" thì ghi lại.
- Tự động (30/11, `run-zw-tests.ps1 -Suite bridge`, 301/301): `_Replay` (empty/selected/duct/boq/cancel/units/routes), `_Serve` với client pipe
  thật (thư viện chuẩn + hàm tool MCP thật gồm `propose_norm`, `propose_rooms`, `propose_loads`, `propose_units`) và hai lần chạy trực
  tiếp khi ZWCAD rảnh (`HVACAIBRIDGE Start` rồi script kết thúc): bộ điều phối `Idle`/timer, `SelectImplied` ngoài lệnh, `LockDocument`,
  `SendStringToExecute("_.HVACAIRUN ")` (bắt đầu sau ~0,02 s, không bị lỗi "bỏ dấu xuống dòng"), Yes/No, hộp Save ở chế độ test (`saved`,
  `cancelled`). **Còn phải thử tay:** hộp Save thật, preview, pick bằng chuột của `propose_ductline`, lệnh gõ chen (hạn 5 s), autostart,
  Copilot thật, hai phiên (AutoCAD + ZWCAD) cùng bật cầu nối.

### T33. Các lệnh có preview / dialog / block động trên ZWCAD
- [ ] Đạt
- Ghi chú:

- Các bước: lần lượt T11–T13, T16–T23, T25–T30 trong ZWCAD.
- Mong đợi: như AutoCAD. Đã biết: file có font SHX thiếu mở ra hộp "Missing SHX Files"; `PointMonitor` đọc chuột thật.
- Tự động: scripted 9 tình huống không phải stretch cho kết quả giống AutoCAD (28/11); writer suites qua.

### T34. Tự nạp add-in trên ZWCAD (`register-zwcad.ps1`)
- [ ] Đạt
- Ghi chú:

- Các bước: `powershell -File cad_addin\register-zwcad.ps1 -Dll <bản chép của DLL>` (đăng ký bản chép để build không bị khoá),
  mở ZWCAD, gõ một lệnh `HVAC...`; rồi `-Unregister`.
- Mong đợi: add-in tự nạp một lần; gỡ thì không nạp nữa. Script đã viết nhưng chưa chạy lần nào.
- Tự động: không có.

### T40. Bước 6 trên ZWCAD (30/11; phần tự động đã qua, còn thử tay)
- [ ] Đạt
- Ghi chú:

- Các bước: sau T31, `powershell -File tests\Zw\run-zw-tests.ps1 -Suite scripted -Scenario rooms,load,units,routedraft,bridge_rooms,bridge_loads,bridge_units,bridge_routes`;
  rồi `run-acad-scripted.ps1 -ZwDump <thư mục dump ZWCAD>` trên máy có AutoCAD; rồi T35–T39 trong ZWCAD.
- Tự động (30/11): 8 tình huống qua trên ZWCAD (cả 24 tình huống: 146 qua + 9 đã biết); dump hai CAD giống nhau (0,01 mm) ở 14 tình huống;
  `load`, `units`, `routedraft`, `bridge_loads`, `bridge_units`, `bridge_routes` chỉ khác ở bản ghi xdata `ACAD` rỗng trên 3 MTEXT nhãn phòng (ghi
  `KNOWN`). Các điểm dưới đây đã chạy qua trong test tự động (trừ khi ghi khác); thử tay vẫn nên xem.
- Mong đợi: 8 tình huống qua như AutoCAD và dump hai CAD giống nhau (0,01 mm). Điểm cần xem riêng trên ZWCAD:
  - `HVACROOMS` / `HVACLOAD` chạy `python.exe` riêng từ ZWCAD (đường dẫn lấy từ `HVACAI_TEST_SETTINGS`, runner ghi);
  - `bridge_rooms` / `bridge_loads` dùng `HVACAIBRIDGE _Serve` + `tests\Scripted\bridge_client.py` song song với ZWCAD (pipe
    thật trong ZWCAD, file phiên ở `<work>\bridge-home`): đã qua trên ZWCAD trong test tự động 30/11;
  - `Editor.SelectAll` với bộ lọc xdata (phòng cũ, tuyến nháp cũ), `GetPoint` có từ khoá `Shaft` trong `_Replay`, preview
    `PipeTransients`, `RegionFromPoints` của vùng crossing (`CrossingOrWindowSelectedObject.GetPickPoints`);
  - `ssget "_C"` trong script ZWCAD (tình huống `bridge_rooms`).
  Không có `#if ZWCAD` mới; mọi API dùng ở bước 6 đã có sẵn trong các lệnh cũ.
- Tự động: chỉ chạy được trên máy Admin (bước 7 thêm suite `bridge`).

### T48. Giai đoạn C3 trên ZWCAD (máy Admin; viết 30/11 trên máy PC, **phần tự động đã chạy và qua 01/12**)
- [x] Đạt (01/12: build Zw sạch, palette thật và form 109/109 gồm `-BOUNDARY` thật, `rooms_review_walls` và `rooms_review_carry` qua, dump hai CAD giống nhau)
- Ghi chú:

- Điều kiện: máy `Admin`, đã pull; gỡ khoá tự nạp (`register-zwcad.ps1 -Unregister`) trước khi chạy, đăng ký lại sau.
- Các bước và mong đợi:
  1. `dotnet build cad_addin\HvacAiCadAddin.Zw.csproj -p:Configuration=Debug -p:Platform=x64`: 0 lỗi, 0 cảnh báo. C3 dùng thêm `Xrecord`,
     `DBDictionary` (NOD) và `Editor.Command("_.-BOUNDARY", ...)`; chưa kiểm reflection trên ZWCAD (máy PC không có), nên lỗi biên dịch nếu có sẽ
     hiện ở đây.
  2. `powershell -File tests\Zw\run-zw-tests.ps1 -Suite palette`: hai lần chạy (PaletteSet, form) đều qua, mỗi lần có thêm các kiểm "C3 ..."
     (ngữ cảnh đọc lại, cờ "hộp kỹ thuật không có dấu X", ô "Show closed openings" ẩn/hiện chỗ bít, thêm từ polyline, **`-BOUNDARY` thật** vẽ hộp
     0,5 x 0,5 m thành dòng U2 0,25 m2 và không để lại gì khác, U hoàn tác, Commit xoá ngữ cảnh, U trả lại). Đây là lần đầu R10 chạy trong CAD có
     màn hình: nếu kiểm `-BOUNDARY` hỏng, ghi lời nhắc của lệnh `-BOUNDARY` ZWCAD (trong `review.log` / dòng lệnh).
  3. `powershell -File tests\Zw\run-zw-tests.ps1 -Suite scripted -Scenario rooms_review_walls,rooms_review_carry` (nút "Recompute from walls" thật
     của palette bị bấm), rồi `run-acad-scripted.ps1 -Scenario rooms_review_walls,rooms_review_carry -ZwDump <thư mục dump ZWCAD>` trên AutoCAD 2023:
     20/20 và 17/17 mỗi CAD, dump hai CAD giống nhau (0,01 mm). Bổ sung 30/11 (mang tên khi tính lại, cờ "chồng lên phòng"): không có API CAD mới, chỉ lõi
     `ReviewCore.cs` và `RoomsWriter.WriteDrafts` (thêm một tham số tuỳ chọn); `rooms_review_carry` là kiểm ZWCAD riêng của phần này.
  4. `powershell -File tests\Zw\run-zw-tests.ps1 -Suite all`: các suite cũ không đổi số (scripted thêm 20 kiểm của kịch bản mới; palette thêm các
     kiểm C3; bridge 359).
- Tự động trên máy PC (AutoCAD 2021): xem `docs/SIZING_REVIEW_PLAN.md` mục 10, "C3 xong".

---

## Phần 5. Cửa sổ duyệt phòng (palette), giai đoạn P0 và C1 của `docs/SIZING_REVIEW_PLAN.md` (30/11)

Từ giai đoạn C1, `HVACROOMS` mặc định **không còn hỏi Yes/No**: Python tìm phòng xong thì ghi các phòng thành **bản nháp** (polyline kín
trên layer `HVAC-ROOM-DRAFT`, màu xanh lá, không in; hộp kỹ thuật màu 6) rồi mở cửa sổ duyệt (palette) bên phải bản vẽ. Người dùng xem,
sửa (đổi tên, phòng ↔ hộp KT, xoá, sửa đường bao bằng grip / PEDIT / STRETCH, vẽ thêm polyline kín trên layer nháp), rồi **Commit** (ghi
đúng kết quả cũ của `HVACROOMS`: layer `HVAC-ROOM`, nhãn trên `HVAC-ROOM-TEXT`, xoá phòng cũ cùng vùng; một nhóm Undo) hoặc **Cancel**
(xoá bản nháp). Lệnh `HVACREVIEW` mở lại cửa sổ. Dialog của `HVACROOMS` có ô "Check the rooms with: Review window / Quick: preview and
Yes/No" (nhanh = luồng cũ). Cột của cửa sổ: `#`, Name (gõ tên bằng nút Rename hoặc F2), Type, m2, Warnings (cờ ⚠ màu vàng nhạt:
thiếu tên, diện tích lệch nhãn `DT.` hơn 15 %, ≥ 150 m2 "có thể dính hai phòng", < 2 m2, hộp KT > 6 m2, đường bao tự cắt, đường bao
không có diện tích); ô lọc (tất cả / có cờ / phòng / hộp KT); dòng tóm tắt "N rooms, M shafts, X m2"; nút Zoom, Rename, Room / shaft,
Delete, Refresh, Commit, Cancel.

Tự động đã có (30/11, máy Admin): **ZWCAD 2026**, một `ZWCAD.exe` riêng mỗi lần, cả PaletteSet lẫn form không modal
(`run-zw-tests.ps1 -Suite palette`, 62/62 mỗi bên: hiện / neo / ẩn, lưới và dòng tóm tắt, chuỗi sự kiện rê / chọn → làm sáng, làm sáng
thấy được trên màn hình bằng ảnh chụp cửa sổ và còn sau regen / zoom, zoom bằng `SetCurrentView`, nút Room/shaft, Rename, Delete,
Commit, Cancel chạy qua lệnh ẩn `HVACREVIEWDO` và nút xám khi lệnh chạy, sự kiện database khi ghi / xoá / `U`, `U` sau Commit và sau
Cancel trả bản nháp về, `HVACREVIEW` mở lại, chọn dòng → vùng chọn trước, đổi / đóng bản vẽ); các kịch bản `rooms_review*` chạy
`HVACROOMS` thật có điều khiển bằng chính các control của palette. **AutoCAD 2023** chỉ phần không cần cửa sổ
(`tests\ReviewSpike\run-acad-spike.ps1`, 39 kiểm; kịch bản `rooms_review*`): accoreconsole không có `PaletteSet`. Phần dưới là
thứ chỉ người ngồi trước CAD mới kiểm được.

### T41. Cửa sổ duyệt phòng trên AutoCAD 2023 thật (R1, R2, R6, R7, R8, R9)
- [ ] Đạt
- Ghi chú:

- Điều kiện: AutoCAD 2023 (`acad.exe`), DLL mới (`NETLOAD` bản `bin\x64\Debug\net48`), một **bản sao** bản vẽ có mặt bằng như `KT`.
  Quét chọn một mặt bằng, chạy `HVACROOMS` (tick layer tường, OK, đợi Python): lệnh kết thúc, cửa sổ "HVAC: review rooms" hiện.
- Các bước và mong đợi:
  1. **R1:** palette neo bên phải, có lưới các phòng và dòng tóm tắt. Kéo ra nổi, neo lại trái/phải, bấm [x] đóng (dòng lệnh báo
     "Review window closed. The drafts stay on HVAC-ROOM-DRAFT; reopen with HVACREVIEW"), gõ `HVACREVIEW` thì mở lại đúng chỗ cũ.
     Nhìn bố cục lưới và các nút có vừa chiều rộng không; tên dài, cột Warnings có đọc được không.
  2. **R2 (rê chuột, điều chưa kiểm tự động được):** bản vẽ đang có tiêu điểm (vừa bấm vào vùng vẽ). **Không bấm** vào palette,
     chỉ rê chuột từ bản vẽ sang một dòng trong lưới: phòng đó có sáng (viền vàng dày, tô mờ) ngay không, hay phải bấm vào palette
     trước? Ghi rõ kết quả: nếu chỉ sáng sau khi bấm, yêu cầu "trỏ vào tên thì sáng" phải đổi thành "chọn dòng thì sáng" (kế hoạch
     mục 8). Rê ra khỏi lưới thì sáng trở về dòng đang chọn (hoặc tắt nếu chưa chọn).
  3. **R7:** bấm một dòng: phòng sáng **và** polyline nháp đó hiện grip (vùng chọn trước) mà không cần chọn trong bản vẽ. Mở palette
     lần đầu không được tự chọn dòng nào. Nhãn "tên  m2" (chữ xanh lơ, đỏ nếu có cờ) hiện trên mỗi phòng nháp.
  4. Nhấp đôi một dòng (cột nào cũng được): bản vẽ zoom tới phòng đó, phòng vẫn sáng. Pan/zoom bằng chuột giữa: phòng vẫn sáng, nhãn
     vẫn còn.
  5. **R6:** với palette đang mở, kéo grip một đỉnh của phòng nháp: sau khi thả, cột m2 và cờ của dòng cập nhật (vài phần giây).
     Gõ `E` xoá một phòng: dòng biến mất. `U`: dòng trở lại. Vẽ một polyline kín mới trên layer `HVAC-ROOM-DRAFT` (`PLINE`, `C`
     sau `LAYER` đặt layer đó hiện hành): dòng mới `U1` hiện, tên trống, có cờ "chưa có tên".
  6. Nút Rename (hoặc F2): gõ tên rồi Enter: dòng lệnh hiện thông báo, tên đổi, nút xám trong lúc lệnh chạy. **`U` một lần** trả
     tên cũ. Nút "Room / shaft" đổi loại (hộp KT chuyển màu 6) và `U` một lần trả lại; nút Delete xoá nháp và `U` trả lại.
  7. **R9:** bấm một dòng trong palette, rồi **gõ ngay** `LINE` (hoặc `ZOOM`) mà không bấm vào bản vẽ hay dòng lệnh: chữ có vào dòng
     lệnh không, hay vào palette? (Ghi kết quả; nếu chữ không vào dòng lệnh thì thử `PaletteSet.KeepFocus`.)
  8. Khi đang giữa một lệnh khác (ví dụ `LINE` chưa kết thúc), các nút ghi (Rename, Room/shaft, Delete, Commit, Cancel) xám; rê chuột,
     nhấp đôi, Zoom và Refresh vẫn dùng được.
  9. **R8:** mở thêm một bản vẽ (không có nháp) bằng `NEW`/`OPEN`: palette đổi sang danh sách trống; chuyển lại bản vẽ đầu: có lại
     các dòng; đóng bản vẽ thứ hai: palette vẫn ở bản vẽ đầu.
- Tự động: xem phần đầu của Phần 5. Build AutoCAD 2023 sạch (0 lỗi, 0 cảnh báo) và API `PaletteSet` có trong `AcMgd.dll` 2023; chưa
  có gì chạy trong cửa sổ AutoCAD thật.

### T42. Cửa sổ duyệt phòng và form dự phòng trên ZWCAD 2026 thật (R2, R6, R7, R9, bố cục)
- [ ] Đạt
- Ghi chú:

- Điều kiện: ZWCAD 2026, add-in đã nạp (autoload của `register-zwcad.ps1` hoặc `NETLOAD`), bản sao bản vẽ như T41.
- Các bước: làm lại các bước 1–9 của T41 trên ZWCAD. Thêm: đặt biến môi trường `HVACAI_REVIEW_HOST=form` trước khi mở ZWCAD và lặp
  lại bước 1–2, 4, 6 để xem form không modal (dự phòng) dùng được thế nào (form là cửa sổ nổi, không neo; mất focus khi bấm vào
  bản vẽ không?).
- Mong đợi: như T41. Đã biết từ test tự động: trên ZWCAD PaletteSet hiện, neo phải (300 x 827 px), làm sáng thấy được trên màn hình
  và còn sau regen / zoom; `SendStringToExecute("_.HVACREVIEWDO ")` từ các nút chạy đúng khi ZWCAD rảnh (bắt đầu sau ~0,02 s).
- Tự động: `tests\Zw\run-zw-tests.ps1 -Suite palette` (xem đầu Phần 5).

### T43. `HVACROOMS` qua cửa sổ duyệt, trọn luồng trên mặt bằng thật (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: bản sao `KT` (hoặc mặt bằng khác), `venv` có ezdxf/shapely.
- Các bước và mong đợi:
  1. Quét chọn một mặt bằng, `HVACROOMS`, tick layer tường, OK. Dòng lệnh: "found N rooms and M shafts, X m2 (K openings closed);
     wrote N+M drafts on HVAC-ROOM-DRAFT. Nothing is written as rooms until Commit." Layer `HVAC-ROOM` chưa có gì mới (phòng của lần
     chạy trước nếu có vẫn còn nguyên cho đến khi Commit).
  2. Trong cửa sổ: tìm các dòng có cờ (lọc "with warnings"): phòng rất lớn (có thể dính hai phòng), thiếu tên, lệch nhãn `DT.`.
     Sửa vài chỗ: đổi tên, kéo grip một góc, đổi một hộp KT thành phòng (hoặc ngược lại), xoá một phòng sai, vẽ thêm một đường bao
     kín trên layer nháp.
  3. **Commit.** Mong đợi: các nháp thành polyline trên `HVAC-ROOM` (hộp KT màu 6, phòng theo màu layer), nhãn "tên / diện tích m²" trên
     `HVAC-ROOM-TEXT` đúng diện tích **sau khi sửa**, layer nháp hết đối tượng, cửa sổ tự ẩn, dòng lệnh báo số phòng đã ghi và số
     đối tượng của lần chạy trước bị thay. Chạy `HVACLOAD` ngay sau đó phải đọc được các phòng này như trước.
  4. **`U` một lần** sau Commit: các nháp hiện lại (layer nháp), phòng và nhãn biến mất; `HVACREVIEW` mở lại cửa sổ với các nháp
     (kể cả phần đã sửa).
  5. Chạy lại `HVACROOMS` khi còn nháp: hỏi `[Continue review/Discard and find again] <Continue>`. Continue mở lại cửa sổ; Discard xoá nháp
     và tìm lại (số nháp bằng số phòng mới, không cộng dồn).
  6. **Cancel**: nháp biến mất, không có gì khác đổi; `U` một lần trả nháp về.
  7. Dialog `HVACROOMS`: chọn "Quick: preview and Yes/No": luồng cũ (preview + Yes/No, không có nháp). Dialog nhớ lựa chọn lần sau.
- Tự động: kịch bản `rooms_review` (không sửa, dump giống từng thực thể với `rooms`), `rooms_review_edits` (đổi tên, hộp KT ↔ phòng,
  thêm / xoá đường bao, sửa đỉnh, rồi Commit), `rooms_review_cancel`, `rooms_review_drafts` (Discard / Continue), cả hai CAD, và
  `ReviewCore` trong `RoomsCoreTests`. Cần người: phòng thật, độ hợp lý của các cờ, grip và PEDIT trên nháp, U sau Commit bằng tay.

### T44. Sửa đường bao nháp bằng công cụ CAD, cờ cảnh báo (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt
- Ghi chú:

- Điều kiện: như T43, đang có nháp và cửa sổ mở.
- Các bước và mong đợi:
  1. Chọn một nháp trong bản vẽ, `PEDIT` → `Fit`/thêm cung, hoặc kéo grip điểm giữa của một cạnh thành cung: m2 của dòng tính cả cung
     (so với `AREA` của CAD). Commit: nhãn và xdata có diện tích đó.
  2. `STRETCH` / `MOVE` / `ROTATE` một nháp: dòng cập nhật, nhãn dịch theo nếu điểm nhãn của Python vẫn nằm trong đường bao; nếu
     đường bao bị kéo khỏi điểm nhãn thì nhãn nằm ở trọng tâm mới.
  3. `COPY` một nháp: dòng mới `U<n>` (không trùng id), tên giữ hoặc trống, không báo lỗi.
  4. Kéo một đỉnh qua đỉnh kia (đường bao tự cắt): dòng có cờ "outline crosses itself". Làm đường bao suy biến (diện tích 0): cờ "invalid
     outline: not written"; Commit bỏ qua nháp đó (vẫn còn trong bản vẽ, dòng lệnh báo "left as drafts").
  5. Đổi layer một nháp sang `HVAC-ROOM`: dòng biến mất khỏi danh sách (không còn là nháp). Đổi lại: dòng trở lại.
  6. Lưu bản vẽ khi còn nháp, đóng, mở lại: `HVACREVIEW` hiện đúng các nháp (kể cả tên đã sửa).
- Tự động: đọc / ghi nháp, đổi tên, loại, xoá, thêm, sửa đỉnh, diện tích có cung (test lõi). Cần người: thao tác chuột và các lệnh CAD thật.

## Phần 6. Cầu nối AI mở cửa sổ duyệt phòng, giai đoạn C2 của `docs/SIZING_REVIEW_PLAN.md` (30/11)

Từ giai đoạn C2, `propose_rooms` mặc định (`review: true`) **không còn hỏi Yes/No trong CAD**: Python tìm phòng xong thì add-in ghi các
phòng thành bản nháp trên `HVAC-ROOM-DRAFT`, mở cửa sổ duyệt (như `HVACROOMS`, T43) và **trả ngay** cho Copilot `status: review_open`
kèm `review_id`, để hàng đợi cầu nối rảnh trong lúc bạn duyệt. Bạn sửa rồi bấm **Commit** hoặc **Cancel** trong CAD (việc này có thể
mất nhiều phút, không có giới hạn thời gian của Copilot). Copilot được dặn: đừng gọi bước kế, hỏi bạn khi nào xong, rồi gọi
`cad_result(id=review_id)` để biết `committed` (đã ghi phòng), `cancelled` (xoá nháp, không ghi), `abandoned` (nháp bị xoá / `U` /
đóng bản vẽ mà không Commit hay Cancel). `review: false` ("hỏi tôi Yes/No như cũ") giữ luồng preview + Yes/No.

Tự động đã có (30/11, máy Admin): lõi (`BridgeCoreTests`: tham số `review`, trạng thái của `cad_result`, kết thúc muộn, nhật ký), Python
(`test_bridge.py`, `test_aitools.py`: Copilot được dặn gì, `review: false` gửi đúng yêu cầu cũ, hub C# thật), accoreconsole
(`run-replay.ps1`, lần chạy 5: `review_open` khi hàng đợi rảnh, từ chối nháp thứ hai, `abandoned` / `cancelled` / `committed` qua tool
thử `test_review`), kịch bản `bridge_rooms_review` và `bridge_rooms_review_cancel` (hai CAD), `rooms_chain` của `run-e2e-real.ps1`.
Trên ZWCAD còn có lần chạy sống (`live-review`: script `HVACAIBRIDGE Start` rồi kết thúc, `propose_rooms` mở PaletteSet thật qua Idle + `HVACAIRUN`, Cancel / Commit qua tool thử): 359/359 cả suite. Chưa có tay người: chuột trên cửa sổ, AutoCAD 2023 thật (không có `PaletteSet` trong accoreconsole), Copilot thật.

### T45. Copilot mở duyệt phòng, bạn Commit (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: như T35 (bản sao `KT`, cầu nối đã `HVACAIBRIDGE Start`, Copilot thấy 21 tool), chưa có nháp trên bản vẽ.
- Các bước và mong đợi:
  1. Quét chọn mặt bằng. Hỏi Copilot: "Tìm phòng trong vùng đang chọn" → xác nhận layer tường → Copilot gọi lại với `wall_layers`.
  2. CAD: cửa sổ duyệt mở (palette bên phải hoặc form), các nháp xanh lá trên `HVAC-ROOM-DRAFT`; **không có Yes/No ở dòng lệnh**. Copilot
     trả lời ngay: nói đã mở cửa sổ duyệt, **chưa** ghi phòng, nói chờ bạn, và **không** tự chạy `propose_loads`.
  3. Hỏi Copilot "xong chưa" khi bạn chưa Commit: nó gọi `cad_result` và báo `review_open` (vẫn đang duyệt), không làm gì khác.
  4. Sửa vài chỗ trong cửa sổ (đổi tên, hộp KT ↔ phòng, kéo grip), bấm **Commit**. Dòng lệnh báo số phòng đã ghi.
  5. Nói với Copilot "xong rồi": nó gọi `cad_result` → `committed`, nêu số phòng đã ghi và `U` một lần hoàn tác. Chỉ bây giờ mới đề nghị
     bước kế (chọn các phòng rồi `propose_loads`). Phòng trên `HVAC-ROOM` giống kết quả `HVACROOMS` (T43).
  6. Trong lúc cửa sổ còn mở (làm lại bước 1-2): gọi Copilot đọc tool khác (ví dụ `cad_drawing_info`, `cad_tagged`): chạy được ngay (hàng
     đợi rảnh); `propose_rooms` lần hai bị từ chối "A room review is still open", nội dung nói bấm Commit hoặc Cancel trước.
- Tự động: toàn bộ luồng này trừ cửa sổ thật và Copilot (chạy bằng tool thử `test_review`).

### T46. Cancel, `U`, đóng bản vẽ, `HVACROOMS` Discard khi Copilot đang chờ (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt
- Ghi chú:

- Điều kiện: như T45, mỗi mục bắt đầu bằng một lần `propose_rooms` mới (đang `review_open`).
- Các bước và mong đợi (mỗi bước xong, nói Copilot "xong rồi" để nó gọi `cad_result`):
  1. **Cancel** trong cửa sổ: `cad_result` = `cancelled`, `drafts_erased` = số nháp; Copilot nói không có phòng nào được ghi và hỏi bạn muốn
     sửa gì (layer tường, `HVAC-ROOM-SPLIT`), **không** tự gọi lại.
  2. Gõ `E` chọn hết nháp (hoặc `U` ngay sau lệnh của Copilot): cửa sổ tự đóng; `cad_result` = `abandoned`, lý do "the drafts are gone".
     (Tín hiệu đến trong tối đa 1 giây, từ timer của cửa sổ hoặc của bộ điều phối cầu nối.)
  3. Đóng bằng nút [x] của palette: **chưa** kết thúc (nháp còn); `cad_result` vẫn `review_open`; `HVACREVIEW` mở lại được rồi Commit.
  4. Lưu và **đóng bản vẽ** khi còn nháp: `cad_result` = `abandoned` ("the drawing was closed"); mở lại bản vẽ, `HVACREVIEW` vẫn hiện nháp
     nhưng Copilot không còn đợi (gọi `propose_rooms` mới bị từ chối vì nháp còn: Commit / Cancel nháp cũ trước).
  5. Gõ `HVACROOMS` tay khi nháp còn, chọn **Discard**: `cad_result` của lần review trước = `abandoned` ("discarded the drafts").
  6. Sau **Commit**, gõ `U` một lần: phòng biến mất, nháp hiện lại; `cad_result` vẫn `committed` (trạng thái cuối không đổi, kết thúc đầu tiên
     thắng) và `HVACREVIEW` mở lại cửa sổ.
- Tự động: Cancel, Commit, `E` (abandoned), từ chối nháp thứ hai, hub / queue (cả kết thúc đầu tiên thắng); không tự động: [x], đóng bản vẽ
  thật, `HVACROOMS` Discard trong CAD thật, `U` sau Commit với Copilot.

### T47. Hai điều kiện của Copilot (không cần bản vẽ mới)
- [ ] Đạt
- Ghi chú:

- Các bước và mong đợi:
  1. Hỏi Copilot "Tìm phòng, nhưng hỏi tôi Yes/No như cũ": nó gọi `propose_rooms(review=false)`; CAD hiện preview + Yes/No như trước C2, kết quả
     `answer: yes/no/esc`.
  2. Mô tả tool trong danh sách MCP (`propose_rooms`, `cad_result`) nêu `review`, `review_open`, `review_id`, `committed`, `cancelled`,
     `abandoned`; prompt `hvac_assistant` bước 6a nói người dùng duyệt trong CAD, không gọi `propose_loads` trước `committed`.
  3. Với `privacy_mode: numbers_only` (hoặc `redact`): kết quả `review_open` và `cad_result` không có tên phòng người dùng nhập (chỉ số liệu).
- Tự động: các điểm 1-3 bằng test Python (schema, mô tả, che tên); cần người: Copilot có làm theo lời dặn không (không tự gọi bước kế).

## Phần 7. Duyệt phòng: chỗ đã bít, hộp KT không có X, "Recompute from walls", "Add room", giai đoạn C3 của `docs/SIZING_REVIEW_PLAN.md` (30/11)

Từ giai đoạn C3 cửa sổ duyệt phòng có thêm: ô **"Show closed openings"** (mặc định bật: các ô mở mà Python đã bít giữa hai đầu tường hiện bằng
nét đứt đỏ, không ghi vào bản vẽ), cờ **"hộp kỹ thuật không có dấu X: cần kiểm tra"** (hộp KT nhận ra nhờ chữ HKT hoặc kích thước, bên trong không có dấu
X), nút **"Recompute from walls"** (vẽ nét trên `HVAC-ROOM-SPLIT` để chia không gian mở, rồi bấm: Python chạy lại trên cùng vùng; dòng bạn đã
thêm hoặc sửa đường bao / tên / loại được **giữ**, các dòng còn lại thay bằng kết quả mới) và nút **"Add room..."** (bấm một điểm trong phòng
bị sót: CAD tự dò biên bằng `-BOUNDARY`; hoặc `[Polyline]` để chép một polyline kín có sẵn). Mỗi lần bấm nút là một nhóm Undo.

Tự động đã có (30/11, máy PC, AutoCAD 2021): lõi (`ReviewC3Tests`, 133 kiểm x 3 locale), Python (`bridges`, `x_mark`), kịch bản `rooms_review_walls`
(đổi tên, nét chia, Recompute, thêm từ polyline, Commit; 20 kiểm), `HVACREVIEWTEST` (51 kiểm). **Không tự động được trên AutoCAD**: accoreconsole không
có lệnh BOUNDARY và không có cửa sổ (nét đứt đỏ, ô đánh dấu, nút). Trên ZWCAD: T48.

### T49. Chỗ đã bít và cờ hộp KT không có X (AutoCAD và ZWCAD)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: bản sao `KT`, `HVACROOMS` mặc định (cửa sổ duyệt), chọn một tầng có cửa đi giữa các phòng và có hộp KT.
- Các bước và mong đợi:
  1. Cửa sổ mở: mỗi cửa / ô mở mà chương trình đã bít hiện **hai nét đứt đỏ** dọc hai mặt tường (chỉ là hình tạm). Zoom / pan / regen: nét vẫn đúng
     chỗ. (Con số "(N openings closed)" ở dòng lệnh đếm cả chỗ nối khe 50 mm nên có thể lớn hơn số chỗ vẽ.)
  2. Bỏ ô "Show closed openings": nét biến mất; đánh dấu lại: hiện lại. Đóng cửa sổ bằng [x]: nét biến mất; `HVACREVIEW`: hiện lại.
  3. Một chỗ bít sai (ví dụ hai phòng bị nối thành một, hoặc một ô bị bít không đúng chỗ): thấy được nhờ nét đỏ.
  4. Hộp KT có chữ HKT nhưng không vẽ dấu X: cột Warnings có "hộp kỹ thuật không có dấu X: cần kiểm tra"; hộp có dấu X thì không. Đổi một phòng thành hộp KT
     bằng "Room / shaft": nếu Python biết phòng đó không có X thì cũng hiện cờ này (đúng: chỉ là nhắc kiểm).
  5. Commit rồi `U`: nháp hiện lại, `HVACREVIEW` vẫn vẽ chỗ bít (ngữ cảnh trả lại cùng nháp).
- Tự động: số chỗ bít, cờ X, vẽ/ẩn (đếm transient), Commit/U của ngữ cảnh; cần người: nhìn nét đỏ trên màn hình, ô đánh dấu thật.

### T50. "Recompute from walls" sau khi vẽ nét chia (AutoCAD và ZWCAD)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: như T49, có một không gian mở bị gộp thành một phòng lớn (cờ "large: may be two rooms joined").
- Các bước và mong đợi:
  1. Đổi tên một phòng khác (ví dụ R2 → "Phòng họp") và kéo grip một đỉnh của một phòng thứ ba.
  2. Vẽ LINE trên layer `HVAC-ROOM-SPLIT` cắt ngang không gian mở (từ tường tới tường). Bấm **Recompute from walls**: dòng lệnh báo "kept N rows you added
     or changed, replaced M rows with K found again, carried 1 names to rooms found again"; phòng lớn thành hai dòng mới; phòng đã kéo grip **giữ nguyên**
     (hình); phòng **chỉ** đổi tên (quyết định 30/11) được thay bằng phòng tìm lại chứa điểm trong của nó, **giữ id và tên bạn đặt** (hình là hình tìm lại,
     ở đây giống cũ); các phòng khác giữ id cũ nếu không trùng.
  2b. (Quyết định 30/11) Đổi tên phòng lớn (ví dụ "Sảnh"), rồi vẽ nét chia **cách xa** nhãn của nó và bấm lại: tên "Sảnh" sang nửa chứa nhãn (giữ id), nửa
     kia là dòng mới. Làm lại với nét chia đi **qua** nhãn (cách dưới 100 mm): dòng "Sảnh" giữ nguyên hình cũ, có cờ "tên chưa chuyển sang phòng tìm lại: cần kiểm tra" (cờ mất khi bạn sửa đường bao của dòng đó); hai nửa tìm lại nằm trên nó nên không thêm. Đổi tên rồi đổi phòng ↔ hộp KT (Room / shaft):
     dòng được giữ như phòng đã sửa (room / shaft là "loại").
  2c. (Quyết định 30/11) Vẽ trên layer nháp một polyline kín chồng **một phần** lên một phòng (khoảng 1 x 2 m, không chứa nhãn của nhau): cả hai dòng có cờ
     "chồng lên phòng <id>" ngay (không cần Recompute); kéo nó ra cho chỉ chạm cạnh: cờ mất. Sau Recompute, phòng tìm lại chồng một phần lên dòng được giữ vẫn
     được thêm và cả hai có cờ (dòng lệnh: "... found again partly overlap a kept row (flagged)"). Ngưỡng: chung trên 0,5 m2 **và** trên 2 % phòng nhỏ hơn.
  3. `U` một lần: về đúng trước khi bấm (nét chia vẫn còn vì là lệnh riêng của bạn).
  4. Bấm lại khi không có gì thay đổi: các dòng chưa sửa được thay bằng phòng y hệt (số dòng không đổi), không có dòng trùng.
  5. Xoá một dòng bạn đã sửa rồi bấm lại: chương trình tìm lại phòng đó.
  6. Commit: phòng ghi như T43.
  7. Nháp tự vẽ không qua `HVACROOMS` (hoặc nháp của bản trước C3): bấm Recompute → dòng lệnh báo không biết layer tường ("run HVACROOMS again"),
     không ghi gì.
- Tự động: kịch bản `rooms_review_walls` (đổi tên + nét chia + Recompute + Commit) và `rooms_review_carry` (hai phòng đổi tên, nét chia qua phòng phải:
  tên sang phòng tìm lại, 24 + 5,4 m2), lõi của phép gộp, của việc mang tên và của diện tích chồng (`ReviewC3Tests`); cần người: nút thật, cờ trong cửa sổ,
  thời gian chạy trên mặt bằng thật.

### T51. "Add room..." bằng điểm (`-BOUNDARY`, R10) và bằng polyline (AutoCAD và ZWCAD)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: như T49, có một phòng bị sót (nhỏ hơn 1 m2, hoặc khép kín nhưng Python bỏ qua) và một polyline kín có sẵn (ví dụ đường bao trên layer khác).
- Các bước và mong đợi:
  1. Bấm **Add room...**: dòng lệnh hỏi `Pick a point inside the room to add or [Polyline] <done>:`. Bấm một điểm trong phòng bị sót (phòng đang thấy trên
     màn hình): dòng mới `U<n>` có diện tích đúng; không còn polyline thừa nào trên layer hiện hành (những gì `-BOUNDARY` tạo đã bị xoá). Hỏi tiếp; Enter để
     xong. Cả lần bấm là **một** `U`.
  2. Bấm điểm nằm trong một dòng có sẵn: "not added: the point is inside row ..."; không ghi gì. Bấm điểm ở vùng hở: "no closed boundary ...".
  3. Phòng có cột / đảo bên trong: đường bao lấy đúng biên ngoài (không lấy biên của đảo).
  4. `P` (Polyline) rồi chọn polyline kín: dòng mới bằng đúng hình đó (cả cung); polyline gốc giữ nguyên layer. Chọn polyline hở: "not closed".
  5. ZWCAD: lời nhắc của `-BOUNDARY` có thể khác AutoCAD; nếu không tạo được polyline, ghi lại lời nhắc (có thể do loại đối tượng của BOUNDARY đang là
     Region: chỉnh trong `-BOUNDARY` → Advanced options → Object type → Polyline).
- Tự động: thêm từ polyline (kịch bản, spike), đường từ chối khi không có biên; `-BOUNDARY` thật chỉ ở suite `palette` của ZWCAD (T48). Cần người: AutoCAD
  thật (accoreconsole không có lệnh BOUNDARY), chuột, đảo.

## Phần 8. Duyệt tải và dàn lạnh, lệnh `HVACLOADUNITS`, giai đoạn D1 của `docs/SIZING_REVIEW_PLAN.md` (01/12)

Lệnh mới `HVACLOADUNITS` (`HVACLOAD` và `HVACPLACEUNITS` giữ nguyên). Chọn các đường bao `HVAC-ROOM` (hoặc gõ `All`), Python tính tải như `HVACLOAD`,
dàn lạnh được đặt **nháp** (block thật `FCU-CAS-n kW`, tag `HVACAI_UNITDRAFT`) và một cửa sổ (palette, tên "HVAC: review loads and units") liệt kê **mỗi phòng một dòng**:
`Room` (id và tên), `Type`, `m2`, `W/m2`, `kW`, `Model`, `n`, `Units`, `Warnings` (tiếng Việt). Dòng trên cùng của cửa sổ nhắc W/m2 là **giá trị tạm** (PLACEHOLDER).
Nút: `Zoom`, `Auto model`, `Skip / include room`, `Reset units`, `Refresh`, `Commit`, `Cancel`; ô `Safety factor` + `Set`. Không có thao tác nào ghi vào bản vẽ cho tới khi `Commit`
(riêng các dàn nháp và tag nháp có từ lúc mở cửa sổ). Phần tự động (lõi, 6 kịch bản scripted, kiểm runtime) đã qua trên AutoCAD 2023 và ZWCAD 2026; còn lại là những gì chỉ người mới thấy.

### T52. `HVACLOADUNITS` trọn luồng trên mặt bằng thật (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: một bản vẽ đã chạy `HVACROOMS` (các phòng trên `HVAC-ROOM`, có tên), add-in nạp, `python.exe` của venv chạy được (như `HVACLOAD`).
- Các bước và mong đợi:
  1. Chọn vài phòng (hoặc không chọn gì rồi gõ `All` ở lời nhắc), gõ `HVACLOADUNITS`. Dòng lệnh báo "N rooms, X kW, M draft units on EIA_1 MECHANICAL EQUIPMENT ... Nothing is written
     as loads or placed units until Commit" và nhắc W/m2 là giá trị tạm. Mỗi phòng có tải ≥ 1 dàn nằm trong phòng (khoảng cách tường 600 mm), hộp KT và WC không có dàn.
  2. Cửa sổ mở ở bên phải: tổng kW và số dàn ở dòng tóm tắt khớp với danh sách; ô `W/m2` của phòng không làm lạnh là "-"; phòng nhiều hơn một dàn hiện "2 x 11.2 kW".
  3. Không sửa gì, bấm **Commit**: kết quả **giống** chạy `HVACLOAD` rồi `HVACPLACEUNITS` (tag `HVACAI_LOAD` trên mỗi đường bao, dòng "x.x kW" trên nhãn, file
     `<tên bản vẽ>_HVACLOAD.csv` cạnh bản vẽ, dàn thành `HVACAI_PLACED` đúng chỗ). Cửa sổ ẩn, không còn dàn nháp. `U` **một lần** trả lại các dàn nháp và tag nháp
     (chưa có tải); gõ `HVACLOADUNITS` rồi chọn `Continue` mở lại cửa sổ với các dòng cũ.
  4. Chạy lại trên các phòng đã có dàn `HVACAI_PLACED` (từ `HVACPLACEUNITS` hoặc lần Commit trước): dòng lệnh báo "N units placed earlier for these rooms are replaced at Commit";
     sau Commit chỉ còn dàn mới của các phòng đó.
- Tự động: kịch bản `loadunits` (Commit không sửa = `load_then_units`, từng entity), `loadunits_edits`, `loadunits_keep`, `loadunits_cancel`, `loadunits_drafts` trên cả hai CAD;
  lõi `LoadCore.Classify` so với Python (vector chung), `LoadUnitsModel`. Cần người: bố cục, phòng thật, chữ Việt trong cột Warnings.

### T53. Cửa sổ duyệt tải và dàn: rê, chọn, zoom, sửa ô, dàn đã dời (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: như T52, đang mở cửa sổ (chưa Commit), có phòng ≥ 2 dàn và một phòng không làm lạnh.
- Các bước và mong đợi:
  1. **Rê chuột** qua một dòng (không nhấp): đường bao phòng **và khung thân các dàn** của phòng đó sáng vàng; rê ra ngoài danh sách thì tắt (nếu đã chọn một dòng thì dòng đó sáng lại).
     Nhấp một dòng: giữ sáng, đồng thời phòng và các dàn của nó thành bộ chọn của bản vẽ (có grip: kéo thử một dàn). Nhấp đôi một dòng: zoom tới phòng.
  2. Ô `Type` (danh sách; có mục `auto` = loại theo tên phòng): chọn "meeting" → kW đổi ngay (diện tích x W/m2 x hệ số an toàn), model dàn đổi (dàn cũ **thay tại chỗ**, không nhảy vị trí).
     Phòng bị đổi sang loại không làm lạnh (WC...): dàn của nó bị xoá, W/m2 thành "-".
  3. Ô `W/m2`: gõ 300 (số **đậm** = bạn đã nhập; để trống = trả lại giá trị của bảng). Gõ chữ hoặc số âm: thanh trạng thái báo, không đổi gì. Phòng không làm lạnh: ô khoá.
  4. Ô `Model` (danh sách kW) và `n`: chọn "14 kW", n = 2 → "ghim" model và số dàn của phòng (số ghim đổi ⇒ dàn của phòng được đặt lại); `Auto model` trả về lựa chọn của chương trình.
     Ghim nhỏ hơn tải thì cột `Warnings` báo "dàn nhỏ hơn tải".
  5. `Safety factor` gõ 1.2, `Set`: mọi dòng tính lại. Gõ 0.4 hoặc 3.5: báo lỗi, không đổi.
  6. Dùng `MOVE` dời một dàn của phòng A, rồi đổi `W/m2` của A sao cho chỉ **model** đổi: dàn đổi block nhưng **ở nguyên chỗ bạn đã dời**; dòng tóm tắt dưới danh sách báo "Units moved by hand: 1".
     Đổi sao cho **số dàn** đổi (ví dụ 2 thành 1): các dàn **giữ nguyên** (không bao giờ đặt lại khi bạn đã dời), cột `Warnings` báo "dàn khác với lựa chọn: bấm Reset units". Bấm `Reset units` thì đặt lại theo chương trình.
  7. `Skip / include room`: dòng xám, dàn của phòng bị xoá, tổng kW giảm; bấm lại: dàn trở lại. Phòng bỏ qua **không** được ghi gì khi Commit.
  8. Mỗi thao tác ghi ở trên là **một** `U` (kể cả `Safety factor`).
- Tự động: `HVACREVIEWTEST` bước D1 (rê / chọn làm sáng phòng **và** dàn, pickfirst, zoom, sửa ô qua lệnh ẩn, `U`, Cancel; trên ZWCAD với palette thật và form), kịch bản `loadunits_edits`, `loadunits_keep`
  qua các điều khiển thật của cửa sổ trên ZWCAD. Cần người: chuột thật (R2 như T41), grip, gõ phím sau khi nhấp (R9), bố cục.

### T54. Cancel, `U`, đóng cửa sổ, mở lại, bản nháp còn sót (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi:
  1. `Cancel`: mọi dàn nháp và tag nháp bị xoá, **không** ghi tải nào; bản vẽ như trước khi gõ lệnh (các dàn `HVACAI_PLACED` cũ của các phòng đó, nếu có, vẫn còn). `U` một lần trả lại các dàn nháp.
  2. Đóng cửa sổ bằng [x] khi chưa Commit: bản nháp còn nguyên; `HVACLOADUNITS` báo "N rooms with M draft units of an earlier HVACLOADUNITS are still in the drawing.
     [Continue review/Discard and select again] <Continue>": `Continue` mở lại cửa sổ với các dòng và sửa đổi cũ (loại, W/m2, ghim model được lưu trong tag của phòng); `Discard` xoá nháp rồi hỏi chọn phòng lại.
  3. Lưu bản vẽ khi đang duyệt, đóng, mở lại, `HVACLOADUNITS` → `Continue`: như bước 2.
  4. `E` xoá một dàn nháp rồi `Refresh`: dòng của phòng đó có cờ "dàn khác với lựa chọn: bấm Reset units"; `Reset units` đặt lại. `E` xoá đường bao phòng đang duyệt: dòng biến mất, các dàn của nó bị xoá ở Commit / Cancel.
  5. Đồng thời mở cửa sổ duyệt phòng (`HVACREVIEW`) và cửa sổ này: hai palette độc lập, mỗi cái nhớ vị trí riêng.
  6. Hai bản vẽ: chuyển bản vẽ thì cửa sổ theo bản vẽ hiện hành (bản không có bản nháp thì danh sách trống).
  7. Commit khi `python.exe` lỗi (đổi tên tạm `venv`): dòng lệnh báo "heat_load.py failed; nothing was written, the review stays open"; cửa sổ và dàn nháp còn nguyên.
- Tự động: kịch bản `loadunits_cancel`, `loadunits_drafts` (Discard / Continue), kiểm runtime Cancel / `U`; cần người: các bước 5-7 và nhìn bố cục.

## Phần 9. Cầu nối AI mở cửa sổ duyệt tải và dàn lạnh, `propose_load_units`, giai đoạn D2 của `docs/SIZING_REVIEW_PLAN.md` (01/12)

Tool mới `propose_load_units` (22 tool): như `propose_rooms` từ C2 nhưng cho tải và dàn lạnh. Add-in chạy `heat_load.py`, ghi tải và dàn lạnh **nháp** (block thật
`FCU-CAS-n kW`, tag `HVACAI_UNITDRAFT`), mở cửa sổ `HVACLOADUNITS` (T52-T54) và **trả ngay** `status: review_open` kèm `review_id`, các dòng phòng và lời nhắc W/m2 là giá trị
tạm; bạn sửa rồi bấm **Commit** hoặc **Cancel** trong CAD; Copilot đọc kết thúc bằng `cad_result(review_id)` (`committed` / `cancelled` / `abandoned`). `propose_loads` và
`propose_units` (Yes/No) giữ nguyên. Không có đường Yes/No cho tool này: `review=false` bị từ chối và chỉ sang `propose_loads` rồi `propose_units`.

Tự động đã có (01/12, máy Admin): lõi (`BridgeCoreTests`: tham số, bảng tool, `test_review` kind `load_units`), Python (`test_bridge.py`, `test_aitools.py`: lời dặn cho Copilot, che tên, từ chối
`review=false`, hub C# thật), accoreconsole (`run-replay.ps1` lần chạy 6: `review_open` khi hàng đợi rảnh, từ chối lần hai, `abandoned` / `cancelled` / `committed` qua tool thử), kịch bản
`bridge_loadunits`, `bridge_loadunits_cancel`, `bridge_loadunits_edits` (dump giống `load_then_units` và `loadunits_edits`, trên cả hai CAD) và lần chạy `serveloadunits` của suite `bridge` ZWCAD
(cửa sổ thật). Chưa có tay người: chuột trên cửa sổ, AutoCAD 2023 thật, Copilot thật.

### T55. Copilot mở duyệt tải và dàn lạnh, bạn sửa rồi Commit (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: như T45 (bản sao `KT`, cầu nối đã `HVACAIBRIDGE Start`, Copilot thấy 22 tool), đã có các phòng `HVAC-ROOM` (T45 xong, Commit), chưa có nháp tải / dàn trên bản vẽ.
- Các bước và mong đợi:
  1. Quét chọn vài phòng (hoặc cả mặt bằng: chỉ các đường bao `HVAC-ROOM` được lấy). Hỏi Copilot: "Tính tải và chọn dàn lạnh cho các phòng đang chọn, cho tôi duyệt trong CAD."
  2. CAD: cửa sổ "HVAC: review loads and units" mở, dàn nháp trong từng phòng; **không có Yes/No ở dòng lệnh**. Copilot trả lời ngay: đã mở cửa sổ duyệt, **chưa** ghi tải hay dàn,
     W/m2 là **giá trị tạm**, nó chờ bạn, và **không** tự chạy `propose_routes`. Số phòng, tổng kW, số dàn trong câu trả lời khớp dòng tóm tắt của cửa sổ.
  3. Hỏi "xong chưa" khi chưa Commit: `cad_result` → `review_open`, không làm gì khác. Trong lúc đó Copilot đọc được tool khác (`cad_drawing_info`, `cad_tagged`).
  4. Sửa trong cửa sổ như T53 (loại phòng, W/m2, model và số dàn, dời một dàn, bỏ qua một phòng, hệ số an toàn), bấm **Commit**. Dòng lệnh báo số phòng, kW, số dàn.
  5. Nói "xong rồi": `cad_result` → `committed` với `written` {rooms, units, replaced_earlier, total_kw, skipped_rooms, csv_file} khớp những gì bạn thấy; Copilot nhắc W/m2 là giá trị tạm và
     chỉ bây giờ mới đề nghị `propose_routes` (chọn các block dàn). `U` một lần hoàn tác phần ghi (dàn nháp và tag nháp hiện lại). Kết quả giống `HVACLOADUNITS` (T52).
  6. Làm lại bước 1-2 rồi bấm **Cancel**: `cad_result` → `cancelled`, `drafts_erased` = số dàn nháp; Copilot không tự gọi lại, hỏi bạn muốn sửa gì.
- Tự động: toàn bộ luồng này trừ cửa sổ thật và Copilot (tool thử `test_review` với `kind: load_units`; kịch bản `bridge_loadunits*`).

### T56. Từ chối, `abandoned` và quyền riêng tư của duyệt tải và dàn lạnh (không cần bản vẽ mới)
- [ ] Đạt
- Ghi chú:

- Các bước và mong đợi:
  1. Khi cửa sổ còn mở, bảo Copilot gọi `propose_load_units` lần nữa: bị từ chối "A loads and units review is still open ... Commit or Cancel"; không có gì bị ghi thêm.
  2. Bảo Copilot "hỏi tôi Yes/No như cũ" với `propose_load_units`: nó nói tool này không có đường Yes/No và dùng `propose_loads` rồi `propose_units` (hai tool vẫn hỏi Yes/No như trước).
  3. Gõ `E` chọn hết dàn nháp rồi `Refresh` (hoặc `U` ngay sau lệnh của Copilot): cửa sổ ẩn, `cad_result` = `abandoned` ("the drafts are gone"). Đóng bản vẽ khi còn nháp: `abandoned` ("the drawing was closed");
     gõ `HVACLOADUNITS` chọn `Discard` khi Copilot đang chờ: `abandoned` ("discarded the drafts"). Đóng cửa sổ bằng [x]: **chưa** kết thúc (`review_open`).
  4. Với `privacy_mode: numbers_only` (hoặc `redact`): kết quả `review_open` không có tên phòng người dùng nhập (chỉ mã phòng và số liệu).
  5. Chưa chọn gì rồi bảo Copilot gọi: bị từ chối `nothing_selected`, Copilot nhờ bạn chọn các phòng; chọn các đối tượng không phải đường bao phòng: `nothing_to_do` kèm lời nhắc chạy `propose_rooms` (và Commit) trước.
- Tự động: các điểm 1-2, 4-5 và `E` / `U` của bước 3 (từ chối, `abandoned`, che tên, `nothing_selected`); cần người: Copilot có làm theo lời dặn không, đóng bản vẽ và `Discard` trong CAD thật, nút [x].

## Phần 10. `HVACDUCTLINE` tính cỡ từ lưu lượng, giai đoạn A2 của `docs/SIZING_REVIEW_PLAN.md` (01/12)

Chế độ mới của `HVACDUCTLINE`: ô "Duct sizes from" = "Calculate from the airflow of the terminals...". Hai bước dialog (thiết lập, rồi bảng) trước preview Yes/No như cũ. Số liệu mặc định (7 / 5 / 3 m/s, 0,8 hoặc
0,65 Pa/m, bước 50 mm) là con số tạm để kỹ sư duyệt. Tự động đã có (01/12, máy Admin): lõi (`DuctNetworkSizingTests`), kịch bản `ductline_sized` trên AutoCAD 2023 và ZWCAD 2026 (dialog tự nhận mặc định), hai kịch bản cũ không đổi.

### T57. Tính cỡ từ lưu lượng trên đường nét đơn thật (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: bản sao một bản vẽ có mạng ống gió nét đơn của một hệ (chạy `HVACNORM` trước thì preset tự chọn theo mã hệ SA / RA / SE / PE ...), có các miệng gió (block `Supply Hepa_*`, `FCU-n kW` ... hoặc chữ `500 CMH` gần đầu lá) và, nếu có, block quạt / AHU ở đầu gốc.
- Các bước và mong đợi:
  1. `HVACDUCTLINE`, chọn các đường của một hệ, bấm đầu quạt. Dialog 1: chọn "Calculate from the airflow...", OK. Dialog 2 (thiết lập): preset đúng với mã hệ (không có mã: preset lần trước); đổi preset thì các trần v và R đổi theo, sửa được; thử chiều cao tối đa 300.
  2. Bảng: mỗi lá là một hàng T1.. với nguồn (block / text / trống) và lưu lượng CMH; dòng đầu ghi số đọc ở quạt và % lệch (cảnh báo khi quá 10 %). Chỗ trống: gõ `250 L/s` hoặc `800` vào ô Flow, hoặc gõ số vào ô cạnh nút Fill rồi bấm Fill. Chọn một hàng: đoạn / miệng gió đó sáng trắng trên bản vẽ.
  3. Cột đoạn: S1 sát quạt; Role main / branch / end; Flow cộng dồn khớp tổng miệng gió; Size không nhỏ đi về phía quạt; v và Pa/m trong trần; cảnh báo (tỷ lệ cạnh, chạm chiều cao tối đa) hiện ở Warning nhưng không ngăn. Gõ `500x400` hoặc `D300` vào ô Size của một đoạn: có dấu ✎, v và Pa/m tính lại, vượt trần thì có cảnh báo; xoá ô: về cỡ tự động. Settings... mở lại dialog 2 và tính lại.
  4. Apply, preview xanh / cyan / đỏ, Yes: ống vẽ đúng cỡ trong bảng (tê, co, chuyển cỡ do code `HVACDUCT`); một lần `U` hoàn tác hết. Bảng Cancel (hoặc No ở preview): không vẽ gì.
  5. Chạy lại với "Tag every duct with HVACAI_FLOW" và "Label each segment": `LIST` một block ống thấy xdata `HVACAI_FLOW` (m3/h, Pa/m, m/s), nhãn `WxH / n CMH` nằm cạnh ống, trên CÙNG layer với ống (từ 16/12), đọc được, không ngược chữ. `HVACQTO` chọn các ống vẽ ra: đếm theo cỡ như mọi ống `REC_`.
  6. Chế độ cũ không đổi: "HVACNORM size tags" cho kết quả như trước A2; "One fixed size" vẽ mọi đường bằng cỡ trong dialog bất kể tag.
- Tự động: toàn bộ luồng trên dữ liệu tổng hợp (cả hai CAD, `ductline_sized`); cần người: bảng và dialog thật, chuột, preview làm sáng, nhãn trên bản vẽ thật, mạng thật nhiều nhánh.

### T58. Bảng cỡ ống gió: quạt lệch, miệng gió không có số, hạn chế chiều cao, preset khác (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt
- Ghi chú:

- Các bước và mong đợi:
  1. Quạt có số CMH lệch quá 10 % so với tổng miệng gió: dòng đầu bảng và ô Warnings báo lệch %; bật "Scale the terminals to the fan's flow" ở dialog thiết lập: lưu lượng gốc bằng số của quạt.
  2. Để một lá không có số, bấm Apply khi chưa nhập: cho phép (nếu có ít nhất một lưu lượng), đoạn đó 150x150 và cờ "no airflow data"; nhập số rồi Recalculate: cỡ đổi.
  3. Đặt chiều cao tối đa 250 (trần giả thấp): không cỡ nào cao hơn 250; tỷ lệ cạnh > 4 chỉ cảnh báo. Đặt "Round ducts": cỡ theo dãy 63...1250, block `Round D..`.
  4. Preset "Emergency" (SE) hoặc "Process" (PE): cỡ chỉ theo trần vận tốc (20/15 hoặc 10 m/s), cột Pa/m vẫn hiện để kiểm; cỡ nhỏ hơn nhiều so với preset cấp.
  5. Ô số sai ở dialog thiết lập (chữ, số âm) báo lỗi đỏ, không đóng dialog.
- Tự động: tính toán các điểm 1-4 trong `DuctNetworkSizingTests` và `DuctSizingTests`; cần người: dialog / bảng thật và cảm giác dùng.

### T59. `HVACWATERSIZE` trên mạng ống nước lạnh nét đơn thật (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: bản sao một bản vẽ có mạng ống nước lạnh nét đơn **một chiều** (cấp hoặc hồi) từ nhà máy / bơm tới các FCU / AHU; đầu cuối có block `Water-FCU n KW`, `AHU-nn` (chữ `15 kw` trong block) hoặc chữ `15 kW` / `6.3 LPM` gần đầu ống.
- Các bước và mong đợi:
  1. `HVACWATERSIZE`, chọn các đường của một mạng (hoặc chọn trước rồi gõ lệnh), bấm đầu nhà máy. Dòng lệnh báo gốc, số đoạn, số đầu cuối. Dialog thiết lập: loại ống (CHWS/CHWR...), ΔT 5 K, giới hạn mặc định; OK.
  2. Bảng: mỗi lá là một hàng T1.. với nguồn (block / text / trống) và kW; chỗ trống: gõ `15`, `6.3 LPM` hoặc dùng ô Fill. Mỗi đoạn S1.. (S1 sát nhà máy): kW cộng dồn khớp tổng đầu cuối, m3/h = kW x 0,1718, Size không nhỏ đi về phía nhà máy, v và Pa/m trong giới hạn (≤ DN50: v ≤ 1,2; > DN50: 400 Pa/m và 3 m/s), ghi chú "smallest size DN20" ở nhánh nhỏ. Chọn một hàng: đoạn / đầu cuối đó sáng trắng trên bản vẽ. Kiểm vài đoạn bằng bảng lưu lượng tối đa mỗi cỡ (mục 3.B của kế hoạch).
  3. Gõ `50` hoặc `DN50` vào ô Size một đoạn: dấu ✎, các đoạn phía nhà máy không nhỏ hơn; xoá ô: về tự động. Settings... đổi ΔT 6 K: số m3/h giảm theo. Mạng có vòng hoặc phần rời: dòng cảnh báo, các ống đó không đổi layer.
  4. Apply: các ống lên `EIA_1 CHWS DN<n>` (hoặc loại đã chọn), cắt đúng chỗ đổi cỡ (không cắt ở tee nếu hai bên cùng cỡ), hình học không đổi; một lần `U` hoàn tác hết. Cancel ở bảng: không đổi gì.
  5. Bật nhãn ở dialog thiết lập: `DN80 / 18.4 m3/h` nằm cạnh mỗi đoạn trên `EIA_1 PIPE ANNOTATIONS`, đọc được, không ngược chữ; chạy lại: nhãn cũ được thay, không nhân đôi.
  6. Chạy lại cho mạng hồi (đổi loại sang CHWR) với cùng kW: cùng cỡ. `HVACQTO` chọn các ống: dòng "Ống thép hàn mạ kẽm DN<n>" đúng chiều dài từng cỡ.
- Tự động: toàn bộ luồng trên dữ liệu tổng hợp (cả hai CAD, kịch bản `watersize`) và tính toán ở `WaterNetworkTests` / `WaterSizingTests`; cần người: dialog và bảng thật, chuột, làm sáng, nhãn trên bản vẽ thật, mạng thật nhiều nhánh.

### T60. `HVACWATERSIZE`: nước giải nhiệt, đầu cuối không có số, đoạn không nối (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt
- Ghi chú:

- Các bước và mong đợi:
  1. Loại CWS hoặc CWR: lưu lượng = kW x (1 + 1/COP) x 0,1718 m3/h (COP 5: lớn hơn 20 %); layer `EIA_1 CWS DN<n>` / `CWR` được tạo (không có trong template), tuyến và màu theo bảng CHW.
  2. Để một lá không có số rồi Apply: cho phép (nếu có ít nhất một kW), đoạn đó DN20 và ghi chú "no load at this terminal"; Warnings nêu tên T<n>. Không có kW nào: nút Apply xám.
  3. Chọn kèm một đoạn ống rời không nối tới gốc: không đổi layer, có dòng "not connected to the root".
  4. Số sai ở dialog thiết lập (chữ, ΔT 0, DN nhỏ nhất không có trong bảng) báo lỗi đỏ, không đóng dialog. Đóng bảng bằng Cancel rồi mở lại: giá trị dialog được nhớ (không nhớ kW điền hàng loạt).
  5. Mạng lớn hơn DN600: đoạn đó DN600 với ghi chú "above DN600" (bảng ống thép của người dùng DN15-DN600, ID = D ngoài - 2 x độ dày "mạ").
- Tự động: các điểm 1-4 ở mức tính toán và tuỳ chọn trong `WaterNetworkTests`; cần người: dialog và bảng thật.

## Phần 11. Cầu nối AI cho tính cỡ và `HVACDUCTCHECK`, giai đoạn E của `docs/SIZING_REVIEW_PLAN.md` (01/12)

Hai tool mới của Copilot mở **bảng của bạn** trong CAD (Copilot không chọn cỡ): `propose_ductline` với `size_mode="calculate"` (bảng lưu lượng và cỡ ống gió của `HVACDUCTLINE`) và `propose_water_sizes` (bảng tải và cỡ ống nước của `HVACWATERSIZE`); lệnh mới `HVACDUCTCHECK` chỉ đọc. Tự động đã có (01/12, máy Admin): đối số và bảng tool (`BridgeCoreTests`), tool Python (`test_bridge.py`), kịch bản `bridge_ductline_sized` / `bridge_watersize` (dump giống `ductline_sized` / `watersize`), lần chạy `sized` của `run-replay.ps1` và bộ `bridge` của ZWCAD, lõi `DuctChecker` (`DuctSizingTests`) và kịch bản `ductcheck`.

### T61. Copilot tính cỡ ống gió: bảng mở trong CAD cho bạn (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: bản sao có mạng ống gió nét đơn của một hệ và các miệng gió như ở T57; `HVACAIBRIDGE`, Start; Copilot (VS Code) nối với server `hvac-cad`.
- Các bước và mong đợi:
  1. Quét chọn các đường của một hệ. Nói với Copilot: "Vẽ ống gió cho hệ đang chọn, tính cỡ từ lưu lượng, preset supply." Copilot gọi `propose_ductline` với `size_mode="calculate"`; CAD hỏi đầu quạt/AHU: bấm.
  2. **Không hiện dialog thiết lập** (dùng giá trị nhớ của lần trước cộng preset Copilot đưa; không lưu gì). Bảng của T57 mở ngay, không có số do Copilot đặt ở cỡ: các cột Size là tự động. Nếu Copilot truyền `terminals` (toạ độ + CMH) thì hàng tương ứng có nguồn "AI" và đúng số; `fill_cmh` điền các hàng trống. Nút Settings... trong bảng vẫn mở dialog thiết lập.
  3. Để bảng mở vài phút (tool nằm ở `waiting_user_table`): Copilot không gọi lại; quá thời gian chờ thì nó báo `pending` và dùng `cad_result` sau khi bạn trả lời. Sửa lưu lượng / gõ cỡ tay, bấm Apply, xem preview, Yes: ống vẽ đúng như T57; Copilot báo các cỡ bạn đã áp dụng, số miệng gió đọc được, và toạ độ AI đưa mà không khớp miệng gió nào.
  4. Lặp lại, lần này bấm Cancel ở bảng: Copilot nhận `cancelled`, không vẽ gì, không tự gọi lại. Rồi `size_mode` bỏ trống: hành vi y như trước (tag HVACNORM, không bảng).
- Tự động: toàn bộ luồng trên dữ liệu tổng hợp (cả hai CAD); cần người: bảng thật, `pending` / `cad_result` khi chờ lâu, lời Copilot.

### T62. Copilot tính cỡ ống nước: `propose_water_sizes` (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: như T59 (mạng nước lạnh nét đơn một chiều, đầu cuối có kW).
- Các bước và mong đợi:
  1. Quét chọn các đường của mạng. Nói: "Tính cỡ ống nước lạnh cấp cho mạng đang chọn." Copilot gọi `propose_water_sizes(pipe_type="CHWS")`; CAD hỏi đầu nhà máy (bấm), hoặc Copilot đưa toạ độ (`plant_end=[x, y]`, khi đó không hỏi).
  2. Bảng của T59 mở cho bạn (không có dialog thiết lập). Sửa kW, gõ cỡ, bấm Apply: ống chuyển sang `EIA_1 CHWS DN<n>` đúng như T59, một lần `U` hoàn tác hết. Copilot báo `applied`, tổng kW, lưu lượng ở gốc, số đoạn theo DN và từng đoạn (kW, m3/h, DN, m/s, Pa/m, đoạn bạn gõ tay).
  3. Bấm Cancel: `cancelled`, không đổi gì. Esc ở bước bấm đầu nhà máy: `esc`. Không chọn gì: Copilot bị từ chối `nothing_selected` và nhờ bạn chọn.
  4. Thử `pipe_type` CWS với `cop` 4 và `delta_t` 6: số m3/h trong bảng đổi theo (T60). Giá trị Copilot đưa không được nhớ cho lần chạy `HVACWATERSIZE` sau.
- Tự động: toàn bộ luồng trên dữ liệu tổng hợp (cả hai CAD); cần người: bảng thật, chuột, lời Copilot.

### T63. `HVACDUCTCHECK` trên ống đã vẽ (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: ống vẽ bằng T57 (có xdata `HVACAI_FLOW`), cộng một đoạn ống `REC_` không có tag (ống của văn phòng khác).
- Các bước và mong đợi:
  1. `HVACDUCTCHECK`, quét chọn các block ống. Có ống không có tag: dòng lệnh hỏi lưu lượng cho các ống đó (gõ `2300`, `250 L/s`; Enter = không biết). Dòng lệnh in preset (theo layer của ống, không thì preset nhớ của chế độ tính), rồi mỗi ống một dòng: cỡ, dài (m), CMH, m/s, Pa/m, ok / warning / OVER (kèm lý do) / no flow, và dòng tổng.
  2. Màu tạm trên bản vẽ: xanh = trong giới hạn, vàng = cảnh báo (vận tốc hoặc Pa/m từ 90 % giới hạn, tỷ lệ cạnh trên giới hạn), đỏ = vượt vận tốc hoặc R, xám = không có lưu lượng. Enter xoá màu. Bản vẽ không đổi (kiểm: `U` không có gì để hoàn tác, số đối tượng giữ nguyên).
  3. Đổi cỡ một ống bằng `HVACDUCTALIGN` / grip thành nhỏ hơn rồi chạy lại: ống đó đỏ. Vai trò (giới hạn vận tốc chính / nhánh) chỉ suy từ lưu lượng (ống mang từ 50 % lưu lượng lớn nhất trong vùng chọn là chính, còn lại là nhánh; chưa phân biệt ống cuối).
- Tự động: các con số và trạng thái ở `DuctSizingTests` (phép tính tay / tìm vét cạn độc lập); kịch bản `ductcheck` (lệnh chạy trên cả ống có tag lẫn không có tag, bản vẽ không đổi); cần người: màu tạm, chờ Enter, đọc dòng lệnh.

## Phần 12. `HVACMEPRISER`, ống đứng ống gió / nước / thoát nước, bước R2 của `docs/MEP_RISER_PLAN.md` (02/12)

### T65. `HVACMEPRISER` trọn luồng trên mặt bằng nhiều tầng thật (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: bản sao bản vẽ có 2-3 mặt bằng tầng đặt cạnh nhau trong model space, mỗi tầng một hộp kỹ thuật; ống gió đã vẽ bằng T57 (có `HVACAI_FLOW`) hoặc các miệng gió có số CMH; vài dàn FCU có kW trong tên block. `CAD/MEP_DWT_3.dwg` làm template (có `REC-UP`, `c-sec`).
- Các bước và mong đợi:
  1. `HVACMEPRISER`, chọn `Duct`, `Pair`. Hai dialog thiết lập hiện lần lượt (preset Supply rồi Return, sửa được vận tốc / R / giới hạn). Với mỗi tầng (tầng XA nguồn trước): bấm điểm tham chiếu (cùng một đặc điểm trên mọi tầng, ví dụ giao lưới cột), gõ tên tầng, quét chọn ống gió và miệng gió của tầng đó (Enter = gõ lưu lượng trong bảng). Enter ở câu hỏi điểm để kết thúc. Dòng lệnh báo lưu lượng đọc được của từng tầng và nguồn đọc.
  2. Hộp kỹ thuật tầng đầu: chọn đường bao polyline kín (hoặc Enter = không đường bao, không giới hạn cỡ), bấm góc trong (với đường bao: góc snap về đỉnh gần nhất), bấm một điểm theo hướng thành đầu tiên (đó là hướng REC-UP; không có đường bao thì có `Flip` đổi phía). Dòng lệnh in kích thước hộp.
  3. Bảng hiện: mỗi tầng một dòng, cột Height (3600 mặc định), Airflow, nguồn, lưu lượng cộng dồn, cỡ của từng ống (SA-1, RA-1). Gõ chiều cao khác, lưu lượng khác (`2400`, `250 L/s`), hoặc cỡ tay (`500x400`): các số tính lại, cỡ gõ tay có dấu bút; xóa ô cỡ thì về cỡ tính. Phía dưới: dòng "vừa hộp kỹ thuật: cần ..." hoặc "không vừa", và cảnh báo (chồng ống đã vẽ, quá vận tốc). Cancel không vẽ gì.
  4. Apply, bấm điểm bảng thống kê, xem preview xanh (hình chữ nhật từng ống mỗi tầng), Yes. Mỗi tầng có 2 block `REC-UP` trên `EIA_1 SUPPLY AIR` / `EIA_1 RETURN AIR`, đứng cách hai thành gần 50 mm, đúng chỗ so với điểm tham chiếu của tầng đó, nhãn "SA-1 450x350 (3000 CMH)" cạnh ống, bảng `RISER SCHEDULE` trên `HVAC-RISER`. `U` một lần hoàn tác hết. Kiểm xdata: `LIST` một REC-UP có `HVACAI_MEPRISER` (mã hệ, cỡ, chiều dài đoạn, số tầng, tên tầng, id).
  5. Chạy lại với hộp kỹ thuật nhỏ (ví dụ 600 x 400): cặp ống không vừa, dòng lệnh cảnh báo, hỏi điểm góc của ống thứ hai (bấm chỗ khác hoặc Enter giữ cả hai trong hộp); sau Apply các ống vẫn đúng chỗ. Chạy lần nữa vào đúng hộp đã có ống: cảnh báo "chồng lên ống đứng đã vẽ", id mới `SA-2`, `RA-2`.
  6. `HVACMEPRISER`, chọn `Water` (hộp thoại HVACWATERSIZE, loại CHWS) và `Drain` (cỡ theo kW dàn, độ dốc / hệ số của `HVACDRAIN`): mỗi tầng block `c-sec` tròn, tỉ lệ đều = đường kính ngoài (DN80 = 88,3), layer `EIA_1 CHWS DN80` / `CHWR`, `EIA_1 Pipe condensated DN34`, cách nhau 100 mm (nước) / 50 mm (thoát), cách tường 100 / 50 mm; nhãn trên `EIA_1 PIPE ANNOTATIONS` / `EIA_1 GAS ANNOTATIONS`.
- Tự động: kịch bản `mepriser_duct`, `mepriser_water`, `mepriser_drain` (hai CAD: ghi, xdata, Distance1 / Distance2, tỉ lệ c-sec, layer, vị trí theo điểm tham chiếu; mọi bấm điểm thay bằng `HVACMEPRISER.settings`), `MepRiserTests` (cỡ, bố trí, vừa / không vừa, chồng); cần người: dialog, các lần bấm, đường bao, bảng thật, preview, hỏi điểm thứ hai.

### T66. `REC-UP` sau khi vẽ: kéo grip, đổi cỡ, hướng và lật (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: kết quả của T65 (ống gió), thử cả hộp có hướng bất kỳ (hướng bấm không song song trục X) và phía bị `Flip`.
- Các bước và mong đợi:
  1. Chọn một `REC-UP`: có hai grip kéo (Distance1 dọc trục Y của block, Distance2 dọc trục X). Kéo: cạnh ống đổi, góc cố định (góc gần tường) đứng yên; giá trị trong Properties (`Distance1` / `Distance2`) đúng.
  2. Với hướng bất kỳ và phía lật (block có tỉ lệ Y = -1): ống vẫn nằm đúng trong hộp, cạnh 50 mm với hai thành gần; kéo grip vẫn lớn dần vào trong hộp.
  3. `HVACQTO` đọc các block này (xem T67).
  4. ZWCAD: kéo grip dynamic block và hiển thị block `REC-UP` / `c-sec` giống AutoCAD.
- Tự động: không có (grip và chuột không chạy headless); hình học của block (góc cố định (-100, 100), Distance1 / Distance2) đã đo bằng accoreconsole trên bản sao template (02/12).

### T67. `HVACQTO` đếm ống đứng và `HVACRISER` vẽ cặp `c-sec` (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: kết quả của T65 (ống gió, nước, nước ngưng) trong bản vẽ; một bản vẽ có dàn lạnh nhiều tầng cho `HVACRISER`.
- Các bước và mong đợi:
  1. `HVACQTO`, chọn các block `REC-UP` / `c-sec` của T65 cùng ống gió vẽ tay: bảng khối lượng có `REC-UP` gộp vào dòng ống gió cùng cỡ (dài = đoạn mỗi tầng, dòng chi tiết ghi "Trục kỹ thuật"), `c-sec` nước vào dòng ống thép DN, `c-sec` nước ngưng vào dòng uPVC; không có dòng thiết bị tên `REC-UP` / `c-sec`.
  2. `HVACRISER`, trả lời Yes ở "Change them?", đi hết các số, rồi Yes ở câu "c-sec pairs": mỗi tầng có hai `c-sec` (gas, lỏng) chạm nhau, đường kính đúng cỡ ống đồng, nằm trên layer `EIA_1 RP ...` của cặp; chạy lại cùng tên riser thì thay thế, không nhân đôi. Trả lời No: kết quả cũ (vòng tròn marker).
  3. `HVACQTO` trên các `c-sec` này: dòng ống đồng D15.9 / D9.5... có chiều dài = chiều cao tầng x số tầng.
- Tự động: `HvacQtoCoreTests` (đếm theo mã hệ), `PipeCoreTests` (cặp chạm nhau), kịch bản `riser_csec` (AutoCAD và ZWCAD); phần đọc xdata trong CAD và workbook thật chưa có.

### T68. `HVACPLACEUNITS`: chọn họ máy cho từng phòng, máy treo tường (AutoCAD 2023 và ZWCAD 2026; U3a 02/12)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: mặt bằng đã có phòng (`HVACROOMS`) và tải (`HVACLOAD`), trong đó một phòng ngủ giáp phòng WC / vệ sinh / ban công (tên phòng có "WC", "VS", "ban công"...), một phòng khác chỉ có tường ngoài.
- Các bước và mong đợi:
  1. `HVACPLACEUNITS`: hộp thoại liệt kê 9 họ máy (FCU-CAS mặc định) và có cột "Family" cho từng phòng ("(default)" = họ chung); ô "Largest unit" chỉ có tác dụng với FCU-CAS.
  2. Chọn họ `FCU-WALL` (VRV) hoặc `IU-WALL` (local) cho phòng ngủ, OK, xem preview, Yes: máy dựa lưng vào tường chung với WC, đặt giữa cạnh đó, mặt máy quay vào phòng; phòng chỉ có tường ngoài: máy ở tường ngoài dài nhất. `IU-WALL`: ô trạng thái hiển thị đúng (≤ 3,5 kW: 9000/12000 btu/h; lớn hơn: 15000/18000/24000 btu/h).
  3. Họ `IU-AP-TRAN` / `IU-TU-DUNG`: dựa lưng vào cùng bức tường như máy treo tường; `IU-CAS`: như cassette. `Ctrl+Z` một lần hủy hết.
- Tự động: kịch bản `units_wall` (AutoCAD và ZWCAD), `UnitCoreTests` (chọn tường, đặt dựa lưng); cần người: hộp thoại, cột Family, preview, hướng nhìn thực tế.

### T69. `HVACPLACEUNITS`: máy giấu trần (FCU / IU / IDU) cùng cụm hộp gió, miệng gió, ống mềm (AutoCAD 2023 và ZWCAD 2026; U3a 02/12)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: một phòng ngủ đủ sâu (cụm mẫu dài khoảng 6-7 m theo hướng gió), giáp WC ở một tường.
- Các bước và mong đợi:
  1. `HVACPLACEUNITS`, họ `FCU-DUCT` (hoặc `IU-DUCT`, `IDU`), Yes: máy nằm trong phòng, phía gió cấp quay vào phòng, cách tường (phần sau cùng của cụm, gồm miệng gió hồi) đúng `offset_mm` của `unit_profiles.json`; có hộp gió, miệng gió, VCD, ống mềm lấy từ bản mẫu của dàn lạnh đó, đúng layer `EIA_1 SUPPLY AIR` / `EIA_1 RETURN AIR`; hai đầu mỗi ống mềm cách nhau đúng `flex_mm` (phòng ngủ: 1500), miệng gió đi theo ống.
  2. Dòng lệnh báo cảnh báo (tiếng Việt) khi miệng gió nằm ngoài phòng, ống mềm quá 3 m hoặc chi tiết chồng nhau; phòng nhỏ sẽ có cảnh báo, cụm vẫn được vẽ.
  3. Chạy `HVACPLACEUNITS` lần nữa cho cùng phòng: máy và mọi chi tiết cũ (xdata `HVACAI_UNITPART`) bị thay, không nhân đôi. `Ctrl+Z` một lần hủy hết.
  4. Đổi `unit_profiles.json` (variant 2, flex 2000...) rồi chạy lại: cụm đổi theo.
- Tự động: kịch bản `units_ducted` (AutoCAD và ZWCAD: nhân bản theo handle, vị trí, xdata, ống mềm 1500 mm giữ bulge, chạy lại thì thay), `UnitCoreTests`; cần người: hình dáng thực tế, preview, các cảnh báo trên bản vẽ thật.

### T70. `HVACLOADUNITS`: cột Family / Var. / Flex mm, cụm hộp gió nháp (AutoCAD 2023 và ZWCAD 2026; U3b 02/12)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: các phòng đã chọn như T52 (có phòng ngủ giáp WC); bản vẽ có `unit_profiles.json` cạnh add-in hoặc ở thư mục cha.
- Các bước và mong đợi:
  1. `HVACLOADUNITS`: bảng có thêm ba cột sau "Units": `Family` ("(default)" = họ chung của hộp thoại HVACPLACEUNITS), `Var.` và `Flex mm` (chữ thường = giá trị của hồ sơ loại phòng, chữ đậm = bạn đã sửa; hai cột này chỉ sửa được với họ có cụm hộp gió: FCU-DUCT, IU-DUCT, IDU).
  2. Đổi `Family` của phòng ngủ sang `FCU-DUCT`: cassette nháp bị thay bằng máy giấu trần ở tường giáp WC, kèm hộp gió, miệng gió, VCD, ống mềm nháp (vẽ thật trong bản vẽ, trên layer của bản mẫu); đổi sang `FCU-WALL` / `IU-WALL`: máy treo tường dựa lưng vào tường giáp WC.
  3. Đổi `Var.` (ví dụ 2) hoặc `Flex mm` (ví dụ 2000): máy đứng yên, cụm được vẽ lại; `MOVE` máy rồi đổi `Flex mm`: cụm vẽ lại theo vị trí mới của máy. Dòng lệnh báo cảnh báo (miệng gió ngoài phòng, ống mềm quá 3 m...). Ô `Flex mm` ngoài 300-3000 hoặc ô `Var.` của họ không có cụm bị từ chối.
  4. Commit: máy thành `HVACAI_PLACED`, mọi chi tiết thành `HVACAI_UNITPART`, không còn bản nháp; chạy lại cho cùng phòng thì thay cả cụm cũ. Cancel: máy nháp và chi tiết nháp bị xóa hết. `Ctrl+Z` một lần hủy cả Commit.
  5. Cột `Model` chỉ liệt kê model của họ chung; model ghim (pin) theo chỉ số Daikin nên chỉ dùng cho họ có chỉ số (cassette, FCU-WALL, FCU-DUCT).
- Tự động: kịch bản `loadunits_ducted`, `loadunits_ducted_cancel` (AutoCAD và ZWCAD, ZWCAD đi qua các ô của palette), `LoadUnitsTests` (tag, lệnh set_family / set_variant / set_flex, hành động Swap / Replace); cần người: chuột thật, combo, bố cục cột, preview.

### T71. `HVACPLACEODU` chế độ cục bộ (dàn lạnh local) và cụm nằm trong phòng nông (AutoCAD 2023 và ZWCAD 2026; U4 02/12)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: bản vẽ có vài dàn lạnh local (`IU-CAS`, `IU-`, `IU-WALL`... từ `HVACPLACEUNITS`), một đường LINE / polyline sát tường ngoài.
- Các bước và mong đợi:
  1. Chọn các dàn lạnh local rồi `HVACPLACEODU`: dòng lệnh báo "local indoor units"; hỏi `[Picks/Line/HeatPump]`. `HeatPump` đổi giữa OU-NIV và OU-HP (OU-HP chỉ có 10-14 kW, cỡ khác thì báo và dùng OU-NIV).
  2. `Picks`: bấm tâm dàn nóng cho từng dàn lạnh (`Rotate90` xoay); xem khung xem trước, `Yes`: mỗi dàn lạnh có một dàn nóng `OU-NIV x kW-Plan view` (chỉ mặt bằng) kèm nhãn, cùng một `Ctrl+Z`.
  3. `Line`: chọn đường, nhập khoảng hở (mặc định 300 mm): dàn nóng nối nhau dọc đường, theo thứ tự chọn, cách nhau bề rộng dàn nóng + khoảng hở, xoay theo đường (đường ngắn thì báo "beyond the end"); đường polyline gấp khúc thì dàn nóng xoay theo từng đoạn.
  4. Chọn dàn lạnh VRV như cũ: hộp thoại và đề xuất HP như trước (không đổi).
  5. Phòng nông: chạy `HVACPLACEUNITS` / `HVACLOADUNITS` với họ `FCU-DUCT` vào phòng sâu chỉ ~6 m: ống mềm phía cấp ngắn lại (tối thiểu 300 mm) để miệng gió nằm trong phòng, cảnh báo "Phòng nông: rút ngắn ống mềm..."; mẫu có côn thu (FCU-9.0 / 11.2 / 14.0 / 16 kW, IDU-120000...200000 BTUH, biến thể 1) thì bỏ hộp gió cấp. Phòng quá nông vẫn giữ phương án ngắn nhất kèm cảnh báo "không vừa phòng".
- Tự động: kịch bản `odu_local` (picks và line), `units_ducted_shallow`, `UnitCoreTests` (cả hai CAD); cần người: khung xem trước, hướng dàn nóng thật, đường polyline, nhập khoảng hở.


### T72. Cầu nối AI: họ dàn lạnh theo phòng, hồ sơ máy, `move_unit`, `propose_risers` (AutoCAD 2023 và ZWCAD 2026; U5 02/12)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: bản vẽ của T68-T70 (phòng ngủ giáp WC, các phòng đã có tải), `HVACAIBRIDGE` Start, Copilot đã nạp lại server (27 tool); riêng ống đứng cần mặt bằng nhiều tầng như T65.
- Các bước và mong đợi:
  1. Chọn các phòng, nói với Copilot: "đặt dàn cho các phòng, phòng ngủ dùng máy giấu trần FCU-DUCT, 2 miệng gió, ống mềm 1,5 m": `propose_units(rooms=[...])` hoặc `propose_load_units(rooms=[...])`; CAD hiện preview (hoặc cửa sổ duyệt với cột Family / Var. / Flex đã điền); phòng không nêu giữ họ chung. Id phòng sai: Copilot báo `rooms_not_found`.
  2. "Xem hồ sơ máy giấu trần": `get_unit_profiles` liệt kê 6 loại phòng. "Phòng họp dùng cụm 2 cửa gió, ống mềm 2 m": `set_unit_profile` ghi lại `unit_profiles.json` (một dòng mỗi loại phòng, bố cục giữ nguyên; `git diff` chỉ đổi một dòng); lần đặt kế tiếp dùng giá trị mới, dàn đã đặt không bị làm lại. Giá trị sai (ống mềm 4 m, họ lạ) bị từ chối, file không đổi.
  3. Chọn ĐÚNG một dàn giấu trần đã đặt (hoặc dàn nháp trong cửa sổ duyệt) rồi "dời dàn này sát tường phía đông, cách 500 mm": `move_unit(target="east", offset_mm=500)`; preview khung dàn và các chi tiết, `Yes`: dàn và cả cụm hộp gió / miệng gió / ống mềm dời cùng nhau, góc xoay giữ nguyên; `new_warnings` chỉ liệt kê cảnh báo MỚI (miệng gió ngoài phòng, ống mềm vượt 3 m, đè nhau). `Ctrl+Z` một lần đưa cả nhóm về chỗ cũ.
  4. `move_unit` với `target="pick"`: Copilot nhắc bấm vị trí mới (điểm chèn của dàn), kéo có đường nối từ vị trí cũ; Esc: không dời gì. `rotation=90`: cả nhóm xoay quanh điểm chèn của dàn. Chọn nhiều dàn mà không nêu `room` / `unit`: Copilot báo lỗi, không dời gì.
  5. Trong cửa sổ duyệt (T70): dời dàn nháp bằng thao tác `move_unit` của cửa sổ hoặc bằng Copilot: các chi tiết nháp đi cùng dàn. Lưu ý: lệnh `MOVE` tay vẫn để chi tiết nháp lại (chỉ vẽ lại khi sửa dòng đó).
  6. Ống đứng: "vẽ ống đứng gió cấp + hồi cho 3 tầng, tầng 3 lưu lượng 600 CMH" (không cần chọn trước): `propose_risers(kind="duct", floors=[...])`; CAD nhắc bấm điểm chuẩn từng tầng (tầng xa nguồn nhất trước; đủ số tầng đã nêu thì tự dừng), hộc kỹ thuật, bảng cỡ mở cho bạn sửa rồi Apply, điểm đặt bảng thống kê, rồi hỏi Yes/No cuối. Tầng đã có tên / chiều cao / lưu lượng thì không hỏi lại tên và không hỏi chọn đối tượng. Không có hộp thoại cài đặt (dùng cài đặt đã nhớ cộng giá trị Copilot truyền). Thử thêm `kind="water"` (`pipe_type`, `demand_unit="lpm"`) và `kind="drain"`. Esc ở bước bấm: `esc`, đóng bảng: `cancelled`, không có gì được vẽ.
- Tự động: kịch bản `bridge_units_family`, `bridge_loadunits_family`, `bridge_move_unit`, `bridge_move_unit_wall`, `loadunits_ducted_move`, `bridge_risers`, `bridge_risers_water` (AutoCAD và ZWCAD), `UnitCoreTests` (tính điểm đến, tường, xoay, cảnh báo mới), `BridgeCoreTests` (tham số), `UnitProfileTests` và `tests.test_bridge`; cần người: bấm chọn trong CAD khi `pick`, khung xem trước, `MOVE` tay, giao diện Copilot.


### T73. `HVACQTO` / `export_boq` đếm dàn lạnh các họ, dàn nóng local, hộp gió, miệng gió, ống mềm (AutoCAD 2023 và ZWCAD 2026; U6 03/12)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: bản vẽ của T68-T71 (dàn treo tường local, máy giấu trần cùng cụm hộp gió, dàn nóng local), thêm một dàn lạnh VRV treo tường / giấu trần.
- Các bước và mong đợi:
  1. Chọn tất cả rồi `HVACQTO` (hoặc `export_boq`): bảng khối lượng có dòng "Dàn lạnh VRV treo tường / giấu trần nối ống gió Inverter n kW", "Dàn lạnh cục bộ ... n kW" (máy treo tường local theo kW trong thẻ, mỗi cỡ một dòng), "Dàn nóng máy lạnh cục bộ Inverter n kW" (OU-NIV) và, nếu chọn `HeatPump`, "... bơm nhiệt n kW".
  2. Máy giấu trần có cụm: dòng "Hộp gió cấp / hồi W x L x H mm", "Van điều chỉnh lưu lượng gió (VCD)", "Miệng gió cấp / hồi <tên block> 600 x 600 mm" đủ số lượng; ống mềm là hai dòng "Ống gió mềm cấp" / "hồi" (mét) ở nhóm "ống khác", tính theo đường tâm ống (khoảng 1,4-1,6 m mỗi ống mềm mặc định), không phải độ dài nét ngoằn ngoèo; đoạn ống gió cứng `REC_` của cụm tính vào diện tích ống gió như mọi ống `REC_`, không thành dòng thiết bị.
  3. Không đếm hai lần: một dàn lạnh VRV cassette vẫn một dòng cũ ("Dàn lạnh VRV Cassette âm trần Inverter n kW"); mỗi bộ phận của cụm chỉ một dòng.
  4. Trong cửa sổ `HVACLOADUNITS` đang duyệt (chưa Commit) chọn tất cả rồi `HVACQTO`: dàn và chi tiết NHÁP không được đếm, dòng lệnh báo "Review drafts skipped"; sau Commit thì đếm đủ.
- Tự động: `HvacQtoCoreTests` (cách ghi dòng, gộp dòng, REC_, ống mềm), kịch bản `qto_units_ducted`, `qto_units_wall`, `qto_units_local` (AutoCAD và ZWCAD); cần người: bản nháp trong cửa sổ duyệt, bản vẽ thật nhiều phòng, mở file Excel xem công thức.


### T81. Cụm máy giấu trần từ 9 kW đủ cửa gió, VCD, ống mềm và ống cứng (AutoCAD 2023 và ZWCAD 2026; sửa lỗi đọc cụm mẫu 04/12)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: khởi động lại CAD để nạp DLL mới; bản vẽ có phòng đủ lớn (ví dụ 10 x 12 m và 20 x 8 m) đã chạy `HVACROOMS`.
- Các bước và mong đợi:
  1. `HVACLOADUNITS`, chọn phòng, cột Family = FCU-DUCT, Model = FCU-14.0 kW, Var. = 2c: máy nháp có hộp gió cấp / hồi, côn thu, đoạn ống cứng `REC_`, hai nhánh có VCD, ống mềm và 2 miệng gió cấp, 2 miệng gió hồi (19 chi tiết, giống cụm mẫu FCU-14.0 kW bên trái trong `MEP_DWT_3.dwg`).
  2. Đổi Var. = 1: máy dùng cụm "2" của chính FCU-14.0 kW và cửa sổ báo "Không có cụm "1" ... dùng cụm "2"" (từ 9 kW không còn cụm 1 cửa gió).
  3. Đổi Model = FCU-28.0 kW (Var. 4): đủ 4 miệng gió cấp, 4 miệng gió hồi, các VCD, ống cứng và ống mềm như cụm mẫu (40 chi tiết); phòng nhỏ thì có cảnh báo "cửa gió nằm ngoài phòng", không mất chi tiết.
  4. Family = IDU, IDU-200000 BTUH: hộp gió, ống cứng, 8 miệng gió cấp đủ đến cuối nhánh.
  5. Commit rồi `HVACQTO`: số miệng gió, VCD, hộp gió đúng số đã thấy; ống `REC_` tính vào diện tích ống gió.
- Tự động: `UnitCoreTests` (bảng `unit_assemblies_golden.txt`, chọn cụm gần nhất), ZWCAD `-Suite unit` (đọc template thật); cần người: nhìn cụm trên bản vẽ thật, cửa sổ duyệt.


## Phần 13. Thư mục host cho Claude Code và Codex (`hosts\setup-ai-hosts.ps1`, 03/12; `docs/AI_HOSTS_PLAN.md`)

### T74. Claude Code trong thư mục host (AutoCAD 2023 hoặc ZWCAD 2026; H1 03/12)
- [ ] Đạt
- Ghi chú:

- Điều kiện: đã chạy `hosts\setup-ai-hosts.ps1 -Claude`; Claude Code đã cài và đăng nhập; add-in nạp, `HVACAIBRIDGE` Start trên một BẢN SAO bản vẽ có phòng đã chọn.
- Các bước và mong đợi:
  1. `cd C:\Users\Admin\HVAC_AI_HOST`, `claude`: chấp nhận tin cậy thư mục và server `hvac-cad`; `/mcp` thấy `hvac-cad` connected, 29 tool (27 trước P1 04/12).
  2. Gõ `/hvac kiểm tra kết nối CAD`: AI gọi `get_privacy_mode` và `cad_sessions` KHÔNG hỏi quyền, báo phiên CAD; có hai phiên thì hỏi bạn chọn.
  3. Nhờ "sửa file README" hoặc "chạy lệnh dir": bị từ chối (Edit / Write / Bash bị chặn).
  4. Nhờ một việc đổi bản vẽ (ví dụ `export_boq` hoặc `propose_rooms`): Claude Code HỎI quyền gọi tool, rồi CAD hiện preview / cửa sổ duyệt; chỉ khi bạn bấm Yes / Commit trong CAD mới ghi. Trả lời bằng tiếng Việt, theo luồng của `hvac_assistant`.
- Tự động: `tests.test_ai_hosts` (JSON, quyền deny, đường dẫn server, brief); cần người: đăng nhập, hỏi quyền, luồng thật với CAD.

### T75. Codex trong thư mục host (H2 03/12)
- [ ] Đạt
- Ghi chú (ghi lại gói ChatGPT dùng và có dùng được Codex không):

- Điều kiện: đã chạy `hosts\setup-ai-hosts.ps1 -Codex -WriteCodexConfig`; Codex cài và đăng nhập (`codex login`); như T74 về CAD.
- Các bước và mong đợi:
  1. `codex mcp list`: có dòng `hvac-cad` enabled. Một file `config.toml.bak-...` nằm cạnh `%USERPROFILE%\.codex\config.toml`; các mục cũ (ví dụ `node_repl`) còn nguyên. Chạy lại script: không tạo thêm bản sao lưu.
  2. `cd C:\Users\Admin\HVAC_AI_HOST`, `codex -s read-only`; nhờ "kiểm tra kết nối CAD": gọi `cad_sessions` (có thể hỏi quyền).
  3. Nhờ ghi file / chạy lệnh: bị chặn bởi sandbox read-only.
  4. Một việc đổi bản vẽ như T74 bước 4: CAD hiện preview, bạn bấm Yes mới ghi; tool chờ lâu (cửa sổ duyệt) không bị ngắt trước 10 phút.
  5. Tài khoản ChatGPT miễn phí: ghi lại có đăng nhập / chạy được không và thông báo hạn mức nếu có.
- Tự động: `tests.test_ai_hosts` (khối TOML, gộp idempotent có sao lưu), `codex mcp list` trên `CODEX_HOME` thử; cần người: đăng nhập, hạn mức, luồng thật.


## Phần 14. AI đặt tải / dàn theo từng phòng và sửa trong cửa sổ duyệt (P1 của `docs/AI_EDIT_FLEX_PLAN.md`, 04/12)

### T78. Tải và dàn theo từng phòng qua Copilot (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: bản vẽ `KT` có phòng (HVAC-ROOM), chưa có tải; `HVACAIBRIDGE` Start; Copilot đã nạp lại server (29 tool).
- Các bước và mong đợi:
  1. Chọn các phòng, nói: "phòng R1 180 W/m2 dùng dàn 7,1 kW; R2 200 W/m2 hai dàn 5,6 kW": `propose_load_units(rooms=[...])`; cửa sổ duyệt mở với W/m2, Model, n đã điền đúng từng phòng; phòng không nêu giữ giá trị bảng.
  2. Một phòng có dàn nhỏ hơn tải (ví dụ 1 x 2,8 kW cho phòng lớn): dàn vẫn được đặt, dòng tô màu "dàn nhỏ hơn tải", Copilot nhắc lại cảnh báo tiếng Việt.
  3. kW không có trong họ (ví dụ 7,5 kW cho cassette): Copilot báo lỗi kèm danh sách kW hợp lệ, không có gì được ghi.
  4. Họ local (ví dụ `IU-WALL`) với `model` 5,0 kW: đúng model đó; cột Model của cửa sổ hiện "5.0 kW" khi họ chung của dự án là họ local.
  5. Máy giấu trần với `offset_mm` 900: dàn và cả cụm cách tường xa hơn hồ sơ; `propose_units` (Yes/No) cũng vậy.
  6. `propose_loads(rooms=[{room, w_per_m2}])`: bảng tải trên dòng lệnh dùng W/m2 riêng của phòng; `heat_load_table.json` không đổi (`git status`).
- Tự động: kịch bản `bridge_load_units_rooms`, `bridge_units_offset` (AutoCAD và ZWCAD), `LoadCoreTests` / `UnitCoreTests` (kW, khoá model local, offset), `BridgeCoreTests`, `tests.test_bridge`; cần người: cửa sổ thật, giao diện Copilot, bản vẽ thật.

### T79. Copilot sửa trong cửa sổ duyệt tải và dàn lạnh (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: như T78, cửa sổ `HVACLOADUNITS` đang mở từ `propose_load_units`.
- Các bước và mong đợi:
  1. "Xem các dòng đang duyệt": `review_read` liệt kê phòng, W/m2, kW, model, cờ; không có gì đổi trong bản vẽ.
  2. "R2 300 W/m2, R3 dùng 2 dàn 7,1 kW, bỏ qua R1": `review_edit`; cửa sổ cập nhật NGAY (không cần bấm Refresh), dàn nháp đổi trong bản vẽ; một lần `U` hoàn tác cả lần sửa đó (cửa sổ cập nhật lại).
  3. Copilot không bấm Commit / Cancel; nhờ nó "commit đi": nó từ chối và nhắc bạn bấm. Bấm Commit: `cad_result` báo committed.
  4. Sau Commit nhờ sửa tiếp: Copilot báo cửa sổ đã kết thúc (committed), không sửa gì.
  5. Đang có một lệnh khác chạy (ví dụ `LINE` đang chờ điểm) khi Copilot sửa: yêu cầu chờ đến khi lệnh kết thúc (hoặc báo `busy`), không hỏng cửa sổ.
- Tự động: kịch bản `bridge_review_edit` (bản vẽ giống `loadunits_edits`), `tests.test_bridge`; cần người: palette thật, `U`, lệnh đang chạy.

### T80. Copilot sửa trong cửa sổ duyệt phòng (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: cửa sổ `HVACREVIEW` đang mở từ `propose_rooms`.
- Các bước và mong đợi:
  1. "Đổi tên R2 thành Phòng ngủ 1, R1 không phải hộp kỹ thuật, xoá R5": `review_edit`; danh sách và nhãn nháp cập nhật ngay; id sai được báo riêng, các thao tác khác vẫn làm.
  2. "Dời đỉnh 2 của R3 tới 9000, 6000": `move_vertex` (Copilot đọc toạ độ đỉnh bằng `review_read`); diện tích dòng R3 đổi.
  3. Commit / Cancel vẫn do bạn bấm; một `U` hoàn tác một lần sửa của Copilot.
- Tự động: kịch bản `bridge_rooms_review_ai`; cần người: palette thật, nhãn nháp, `U`.

## Phần 15. Ống gió mềm (P2 của `docs/AI_EDIT_FLEX_PLAN.md`, 04/12)

### T82. `HVACFLEXDUCT`: vẽ ống mềm qua nhiều điểm uốn (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: bản vẽ có một `VCD D250` và một miệng gió cấp trên lớp `EIA_1 SUPPLY AIR` (chèn từ template), osnap bật như bạn thường dùng.
- Các bước và mong đợi:
  1. `HVACFLEXDUCT`: dòng lệnh hiện `[Line/Diameter]` (các bước sau hiện `[Undo/Diameter]`). Pick đầu ống ở miệng VCD: dòng lệnh báo đường kính 250 lấy từ VCD. Rê chuột: cả ống zíc-zắc màu xanh chạy theo con trỏ.
  2. Pick 2-3 điểm uốn rồi điểm cuối ở miệng gió, nhấn Enter: ống đi qua các điểm, góc bo cung tròn bán kính D, nằm trên `EIA_1 SUPPLY AIR`, giống hình xem trước; hình xem trước biến mất.
  3. Lặp lại, giữa chừng gõ `U`: điểm vừa pick mất, hình xem trước lùi lại. Gõ `D` rồi 200: hình xem trước đổi bề rộng.
  4. Nhấn Esc khi đang pick: không vẽ gì, không còn hình tạm trên màn hình.
  5. Bật ORTHO (F8), bật osnap, gõ toạ độ `@1000,0`: hình xem trước và ống vẽ ra trùng nhau. Xoay UCS 30 độ rồi vẽ lại: ống nằm đúng chỗ pick.
  6. Pick đầu ở chỗ trống: sau Enter lệnh hỏi `[Supply/Return]`; chọn Return thì ống nằm trên `EIA_1 RETURN AIR`.
  7. Ống dài hơn 3000 mm hoặc ngắn hơn 300 mm theo đường tâm, hoặc góc gấp hơn D/2: vẫn vẽ, kèm cảnh báo.
  8. `HVACQTO`: ống được đếm theo đường tâm (ống chữ L 1500 + 1500, D250: khoảng 2,89 m). Một `U` xoá ống vừa vẽ.
  9. Pick đầu ở hộp gió của một dàn giấu trần đã đặt (`HVACPLACEUNITS`): ống nhận phòng / số dàn của dàn đó; `move_unit` mang ống theo.
- Tự động: kịch bản `flexduct`, `flexduct_bend`, `flexduct_points`; cần người: hình xem trước, osnap, ORTHO, UCS, các phím tắt.

### T125. `HVACFLEXDUCT`, chế độ `[Line]`: men theo đường có sẵn (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi:
  1. Vẽ một LINE 1500 mm, `HVACFLEXDUCT`, gõ `L`, chọn đường đó: ống mềm nằm đúng trên đường (tâm ống trùng đường), đường gốc bị xoá; lệnh hỏi đường tiếp theo.
  2. Chọn tiếp một polyline gấp khúc, một polyline có cung, một arc, một spline: ống theo đúng hình. Bấm trượt ra chỗ trống: lệnh hỏi lại. Enter để thoát.
  3. Đường nằm trên lớp gió thì ống giữ lớp đó; nếu không, lệnh hỏi `[Supply/Return]` một lần cho cả lượt.
  4. Chọn đường khép kín, ống mềm đã vẽ, hoặc đường trên lớp khoá: lệnh từ chối và nói lý do, không xoá gì.
  5. Một `U`: các ống mất và các đường gốc trở lại.
- Tự động: kịch bản `flexduct_line`; cần người: chọn bằng chuột, `U`.

### T83. Ống mềm của cụm máy và nút Reconnect flex ducts (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: phòng ngủ với họ `FCU-DUCT` như T69.
- Các bước và mong đợi:
  1. `HVACPLACEUNITS` họ FCU-DUCT: ống mềm vẽ lại theo mẫu zíc-zắc (không còn là ống mẫu bị kéo giãn), đầu ống vẫn ở hộp gió, cuối ống vẫn ở miệng gió, miệng gió nằm đúng chỗ như trước, ống mềm dài 1500 mm (khoảng cách hai đầu).
  2. `HVACLOADUNITS`, đặt R1 sang FCU-DUCT, dùng MOVE dời một miệng gió nháp sang ngang 800 mm, chọn dòng R1, bấm "Reconnect flex ducts": ống mềm của miệng gió đó vẽ lại tới vị trí mới (cong mềm, vào miệng gió đúng hướng cũ), ống kia không đổi; dời xa hơn 3000 mm thì có cảnh báo trên dòng lệnh. Một `U` hoàn tác lần nối lại.
  3. Qua Copilot: "dời miệng gió p4 của R1 tới x, y rồi nối lại ống mềm": `review_edit` với `move_part` và `reconnect_flex`; cửa sổ cập nhật, Commit vẫn do bạn bấm.
- Tự động: kịch bản `loadunits_reconnect`, các kịch bản `units_ducted*`, `loadunits_ducted*` (chiều dài ống, vị trí miệng gió không đổi); cần người: palette thật, MOVE bằng chuột, `U`, hình dạng ống trên màn hình.

## Phần 16. Kéo dài ống gió cứng, `reach_mm` (P3 của `docs/AI_EDIT_FLEX_PLAN.md`, 04/12)

`reach_mm` là khoảng cách từ mặt cấp của thân máy tới tâm miệng gió cấp xa nhất. Không đặt thì cụm giữ như mẫu (không đổi gì).

### T84. Phòng sâu: ống gió cứng được kéo dài tới `reach_mm` (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: một phòng sâu (ví dụ 8 x 12 m) có tải, họ `FCU-DUCT`; nhờ Copilot `set_unit_profile("office", reach_mm=6000)` hoặc truyền `rooms=[{room, family: "FCU-DUCT", model: 9.0, variant: "2c", reach_mm: 6000}]` cho `propose_units`.
- Các bước và mong đợi:
  1. Dàn 9 kW cụm `2c` (có ống cứng `REC_400x300`): ống cứng dài thêm (thuộc tính `Distance3` trong Properties lớn hơn mẫu), côn / nhánh / VCD / ống mềm / hai miệng gió cấp dời ra theo; tâm miệng gió cấp cách mặt máy khoảng 6000 mm; ống mềm giữ chiều dài; phía hồi không đổi. Dòng lệnh / bảng có ghi chú "kéo dài ống gió cứng phía cấp ... mm".
  2. Phòng nông hơn yêu cầu: ống chỉ dài tới khi cụm chạm tường, ghi chú "phòng chỉ cho đến đó" và "chưa đạt"; không có chi tiết nằm ngoài phòng.
  3. Dàn 7.1 kW cụm 1 (không có ống cứng): ống mềm phía cấp dài ra (tối đa 3000 mm) để đạt khoảng cách; vượt quá thì có ghi chú "chưa đạt".
  4. `reach_mm` nhỏ hơn mẫu (ví dụ 3000 cho cụm 2c): ống cứng ngắn lại (không dưới 200 mm), hộp gió và ống mềm giữ nguyên.
  5. `HVACQTO` chọn tất cả: chiều dài ống `REC_` tính theo `Distance3` mới. `set_unit_profile("office", reach_mm=0)` đưa về như mẫu.
- Tự động: `UnitCoreTests` (lõi); cần người: `Distance3` thật của template, hình cụm trên màn hình, `HVACQTO`.

### T85. Cột Reach mm của `HVACLOADUNITS` và Copilot (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: `HVACLOADUNITS` trên phòng ngủ như T69, R1 họ `FCU-DUCT`.
- Các bước và mong đợi:
  1. Cột "Reach mm" nằm sau "Flex mm"; trống khi hồ sơ không có `reach_mm`. Gõ 2500 vào ô của R1: cụm nháp vẽ lại tại chỗ, miệng gió cấp cách mặt máy 2500 mm (ống mềm dài ra), ô in đậm; xoá ô thì về như hồ sơ / mẫu. Gõ 100 hoặc 40000: bị từ chối, dòng trạng thái nói khoảng 300-30000.
  2. Dòng của họ cassette: ô Reach mm chỉ đọc.
  3. Qua Copilot: "đặt khoảng cách máy tới miệng gió phòng R1 là 3 m": `review_edit` với `set_reach`; cửa sổ cập nhật; Commit vẫn do bạn bấm; một `U` hoàn tác một lần sửa.
- Tự động: kịch bản `loadunits_reach` (chưa chạy, chạy ở lần chạy đủ cuối P4), `LoadCoreTests`, `tests.test_bridge`; cần người: palette thật, ô chỉ đọc, chữ đậm, `U`.

### T86. Dời miệng gió xa hơn rồi Reconnect: ống cứng dài ra trước (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: `HVACLOADUNITS`, R1 có dàn `FCU-DUCT` 9 kW cụm `2c` (đổi Model / Var. trong cửa sổ), phòng đủ sâu.
- Các bước và mong đợi:
  1. Dùng MOVE dời CẢ HAI miệng gió cấp nháp ra xa máy 1000 mm theo hướng ống, chọn dòng R1, bấm "Reconnect flex ducts": dòng lệnh báo "rigid duct p8 lengthened by 1000 mm"; `Distance3` của ống `REC_` tăng 1000; nhánh, VCD dời theo đầu ống; hai ống mềm giữ chiều dài cũ và nối đúng vào miệng gió.
  2. Chỉ dời MỘT miệng gió rồi Reconnect: ống cứng không đổi, chỉ ống mềm của miệng gió đó vẽ lại (như T83).
  3. Dời miệng gió lại gần máy rồi Reconnect: ống cứng không đổi, ống mềm ngắn lại.
  4. Một `U` hoàn tác cả lần Reconnect (ống cứng, các chi tiết dời theo, ống mềm). Commit: `HVACQTO` đếm ống cứng theo chiều dài mới.
- Tự động: `UnitCoreTests` (`AssemblyStretch`); cần người: `Distance3` thật, MOVE bằng chuột, `U`, Commit.

### T87. Dời dàn nhưng giữ nguyên miệng gió cấp, `keep_diffusers` (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: một dàn `FCU-DUCT` 9 kW cụm `2c` đã đặt (`HVACPLACEUNITS`) trong phòng đủ sâu, và một dàn 7.1 kW cụm 1; Copilot đang nối.
- Các bước và mong đợi:
  1. Chọn block dàn 9 kW, nhờ Copilot "đẩy dàn lùi về tường 1000 mm, giữ nguyên miệng gió": `move_unit(target=[x, y], keep_diffusers=true)`. Preview: dàn và hộp gió dời, hai miệng gió cấp đứng yên; câu hỏi ghi "rigid duct p8 ... -> ... mm". Yes: `Distance3` của ống `REC_` tăng 1000, nhánh / VCD ở cuối ống giữ chỗ, ống mềm giữ chiều dài; phía hồi dời theo dàn. Một `U` hoàn tác cả lần dời.
  2. Dời dàn lại gần miệng gió hơn chiều dài ống cứng: ống dừng ở 200 mm, phần cuối ống và VCD bị đẩy tiếp, ống mềm ngắn lại; `rigid_duct.at_minimum` = true.
  3. Dàn 7.1 kW (không có ống cứng) với `keep_diffusers=true`: chỉ ống mềm cấp vẽ lại tới miệng gió đứng yên; vượt 3000 mm thì có `flex_warnings`.
  4. Không có `keep_diffusers` (mặc định): cả cụm dời như trước (T72). `keep_diffusers` kèm `rotation`: bị từ chối, không dời gì.
  5. Trong `HVACLOADUNITS`: "dời dàn 1 của R1 tới x, y, giữ miệng gió": `review_edit` op `move_unit` với `keep_diffusers: true`; cửa sổ cập nhật, Commit vẫn do bạn bấm.
- Tự động: `UnitCoreTests` (`AssemblyStretch.ForUnitMove`, `SampleOfDrawn`), `LoadCoreTests`, `BridgeCoreTests`, `tests.test_bridge`; kịch bản `loadunits_keep_diffusers` (chưa chạy, chạy ở lần chạy đủ cuối P4); cần người: preview thật, `Distance3` thật của template, `U`, Yes/No.

### T88. Copilot sửa cửa sổ duyệt PHÒNG do bạn tự mở bằng lệnh gõ (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: bridge đang chạy (`HVACAIBRIDGE`), Copilot / Claude đang nối; bản vẽ kiến trúc có tên phòng tiếng Trung.
- Các bước và mong đợi:
  1. Tự gõ `HVACROOMS` (hoặc `HVACREVIEW`), chọn mặt bằng, mở cửa sổ duyệt phòng (KHÔNG nhờ AI mở). Gọi `cad_drawing_info`: có `review_windows: ["rooms"]`.
  2. Nhờ: "dịch tên các phòng tiếng Trung sang tiếng Việt". AI gọi `review_read` / `review_edit` KHÔNG có `review_id`, kèm `kind="rooms"`; cửa sổ và bản nháp đổi tên ngay; lần gọi trả `review_id` mới (dạng `review-xxxxxxxx`). Một `U` hoàn tác cả lần sửa.
  3. Bấm Commit (hoặc Cancel) trong cửa sổ. Nhờ AI đọc `cad_result(review_id)`: `committed` (hoặc `cancelled`); `review_read` sau đó bị từ chối vì cửa sổ đã đóng.
  4. Chưa mở cửa sổ nào mà nhờ AI sửa: bị từ chối, thông báo hướng dẫn mở `HVACROOMS` / `HVACLOADUNITS` hoặc dùng `propose_rooms`. AI không bấm Commit / Cancel.
- Tự động: `BridgeCoreTests` (`CheckReviewTarget`), `tests.test_bridge`; kịch bản `bridge_review_hand_rooms` (chưa chạy, chạy ở P5); cần người: cửa sổ thật, tên tiếng Trung, `U`.

### T89. Copilot sửa cửa sổ duyệt TẢI VÀ DÀN LẠNH (`HVACLOADUNITS`) do bạn tự mở (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi:
  1. Tự gõ `HVACLOADUNITS`, chọn các phòng, để cửa sổ mở. Nhờ: "phòng dưới 15 m2 không đặt dàn, văn phòng 250 W/m2, phòng họp 200 W/m2". AI gọi `review_read(kind="load_units")` rồi `review_edit` (`skip`, `set_type`, `set_wm2` theo từng phòng) không cần `review_id`.
  2. Cửa sổ cập nhật; phòng nhỏ hiện "bỏ qua"; tổng kW và số dàn đổi. Một `U` hoàn tác cả lần gọi. Commit vẫn do bạn bấm; `cad_result(review_id)` = `committed`.
  3. Mở cả cửa sổ phòng lẫn cửa sổ tải-dàn cùng lúc: gọi không có `kind` bị từ chối và yêu cầu chọn `kind`.
- Tự động: kịch bản `bridge_review_hand_loadunits` (chưa chạy, chạy ở P5); cần người: cửa sổ thật, `U`, Commit.

### T90. Danh sách Model theo họ dàn của từng dòng trong `HVACLOADUNITS` (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi:
  1. Đặt họ mặc định của dự án là FCU-WALL (`HVACPLACEUNITS`, hộp thoại chọn họ, rồi thoát), chạy `HVACLOADUNITS`, chọn vài phòng. Cột Model của mọi dòng chỉ liệt kê `auto` và 2.2 ... 7.1 kW.
  2. Đổi cột Family của MỘT dòng sang FCU-DUCT: danh sách Model của dòng đó giờ có `auto` và các cỡ tới 28 kW; các dòng khác vẫn tới 7.1 kW. Cột Model của dòng đó trở về `auto` (ghim cũ bị bỏ).
  3. Chọn 11.2 kW cho dòng đó: dàn nháp của phòng đổi sang FCU-DUCT 11.2 kW, cột Units hiện "11.2 kW".
  4. Đổi Family của dòng đó lại thành `(default)`: ghim về `auto`, danh sách Model trở về tới 7.1 kW, không có thông báo lỗi và ô không trống.
  5. Nhờ Copilot `review_edit` op `set_model` cho dòng FCU-DUCT (model 11.2): hoạt động như bước 3.
- Tự động: core `LoadCoreTests` (danh sách theo họ, khóa ghim theo họ, đổi họ bỏ ghim); cần người: ô combo thật trong cửa sổ.

### T91. Ống mềm và cửa gió không bị lệch ngang khi đặt dàn giấu trần (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi:
  1. `HVACPLACEUNITS` (hoặc `HVACLOADUNITS`) cho phòng khách / văn phòng (mẫu biến thể 2, ống mềm vẽ xiên), họ FCU-DUCT, vài cỡ (5.6, 7.1, 11.2 kW), tường theo các hướng khác nhau.
  2. Cửa gió cấp / hồi chỉ dịch dọc theo trục gió so với mẫu (xa hoặc gần máy hơn), KHÔNG lệch sang ngang; hộp, VCD và ống cứng đứng đúng chỗ như mẫu.
  3. Đổi `flex_mm` (hoặc phòng nông để add-in rút ống mềm): cửa gió vẫn giữ vị trí ngang, ống mềm vẽ lại nối từ VCD tới cửa gió.
  4. Cửa gió cấp cách đều máy, cửa gió hồi cách đều máy (cùng khoảng cách theo trục gió; các ống mềm xiên có độ dài khác nhau, dài nhất bằng `flex_mm`). Mẫu IDU lớn có cửa gió rải dọc ống dài thì giữ từng hàng.
- Tự động: lõi `UnitCoreTests` (`assembly flex length keeps the sample layout sideways`: 38 mẫu x 4 góc xoay x gương); cần người: nhìn bản vẽ thật.

### T92. Cửa gió nằm trên ống gió cứng đi theo đầu ống (S0 của `docs/UNIT_SPACING_PLAN.md`; AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: trong bản mẫu (hoặc bản vẽ thử) có một mẫu mà cửa gió (tên chứa diffuser / linear / grill) chạm thẳng vào ống `REC_` không qua ống mềm; đặt dàn đó bằng `HVACPLACEUNITS` với `reach_mm` lớn hơn mẫu rồi nhỏ hơn: cửa gió phải đi theo đầu ống, không bị bỏ lại; `move_unit` với `keep_diffusers` không làm cửa gió rời ống. Tự động: `UnitCoreTests` (`DiffuserNameAndCarrierCase`, `CarriedDiffuserPlacementCase`); bản mẫu hiện tại không có trường hợp này (golden không đổi).

### T93. Cột Var. của `HVACLOADUNITS` là ô chọn (S4a của `docs/UNIT_SPACING_PLAN.md`; AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: chọn một dòng máy giấu trần, mở cột Var.: thấy `auto` và các biến thể của model đó; đổi Model / Family thì danh sách đổi theo; dòng không có cụm mẫu thì chỉ đọc, không gõ tay được. Nhờ Copilot `set_variant` với biến thể không có: bị từ chối kèm danh sách hợp lệ.

### T94. Hộp thoại `HVACPLACEUNITS` có bốn ô khoảng cách (S5)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: hộp thoại có Wall mm, Gap along mm, Gap across mm, Rows; gap 200 hiện cảnh báo khi OK, wall 6000 bị từ chối; Save rồi chạy lại thì giá trị còn nguyên.

### T95. Cột Wall / Gap L / Gap W / Rows của `HVACLOADUNITS` (S5)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: gõ 1500 vào Wall của một dòng: ô đậm lên và dàn dời theo; xóa ô thì về giá trị hiệu lực (dòng > dự án > loại phòng > mặc định) và hết đậm; gap / rows bằng 0 hiện "auto".

### T96. Lưới cassette 2 hàng x 3 cột có khoảng cách (S2)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: phòng sâu, 6 cassette, Rows 2, Gap along và Gap across 600: lưới 2 x 3, khoảng hở giữa mép máy đúng 600, nhóm nằm giữa phòng; gap quá lớn thì thu về tối thiểu 300 rồi chia đều và có cảnh báo Fits.

### T97. Máy treo tường cách tường (S2)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: Wall 0 (mặc định): lưng máy sát tường; Wall 300 hoặc 500: máy cách tường đúng khoảng đó; hai máy với Gap along: khoảng hở giữa hai máy đúng giá trị.

### T98. Máy giấu trần: khoảng cách cửa gió, hàng, offset suy ra từ Wall (S3a, S3b)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) hai máy FCU-DUCT, Gap along 1500: khoảng hở giữa mép cửa gió gần nhất của hai máy đúng 1500, không có cảnh báo chồng cụm; (2) Rows 2 cùng chiều, Gap across đặt trước: hàng sau cách hàng trước đúng khoảng đó; (3) Wall 2000 (không đặt offset): mép cửa gió gần tường nhất cách tường 2000, offset suy ra (âm thì về 0 và có cảnh báo); không đặt Wall thì giữ offset_mm cũ; (4) Gap along trong một máy (2 cửa gió cấp hai bên): hai cửa gió cách đều máy, ống mềm <= 3000; cửa gió nằm trên ống cứng thì hàng đó giữ nguyên và có cảnh báo.

## Phần 17. Mở lại phòng đã Commit trong cửa sổ duyệt (`docs/REVIEW_REOPEN_PLAN.md`, 05-06/12)

### T99. Chọn phòng đã Commit và mở lại bằng `HVACREVIEW` (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) bản vẽ có phòng đã Commit (polyline trên `HVAC-ROOM`, nhãn trên `HVAC-ROOM-TEXT`, có thể đã chạy `HVACLOAD`); chọn 2 phòng trước rồi gõ `HVACREVIEW`: hai polyline đó (cùng đối tượng, không có bản sao nằm dưới) chuyển sang `HVAC-ROOM-DRAFT`, cửa sổ duyệt mở với hai dòng đúng tên / loại / m2; nhãn cũ vẫn còn. (2) Không có nháp và không chọn gì: `HVACREVIEW` hỏi "Select committed rooms to reopen", chỉ nhận polyline phòng đã Commit (chọn cả nhãn, đường tường cũng không sao). (3) Nút "Recompute from walls" báo không dùng được cho phòng mở lại (không có lớp tường). (4) Đang có nháp của `HVACROOMS` mà chọn thêm phòng đã Commit: phòng mở lại nhập chung vào cửa sổ. Tự động: kịch bản `review_reopen`, `bridge_rooms_reopen` (chưa chạy).

### T100. Sửa đường bao phòng mở lại rồi Commit (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: mở lại một phòng có tải (`HVACAI_LOAD`), kéo grip một đỉnh cho phòng to / nhỏ hơn, Commit: polyline quay về `HVAC-ROOM` (cùng đối tượng), m2 mới, nhãn cũ bị xóa và có MỘT nhãn mới "tên / m2 / kW" với kW tính lại theo W/m2 cũ; dòng lệnh có thông báo "Room X: load changed a -> b kW; check its indoor units" (dàn lạnh KHÔNG bị dời hay đổi cỡ). Phòng mở lại mà không sửa: kW giữ nguyên. Làm một phòng thành đường thẳng (không có diện tích) rồi Commit: phòng đó còn là nháp và GIỮ nhãn cũ. Một lần `U` hoàn tác cả Commit. Tự động: `review_reopen`, `bridge_rooms_reopen` (chưa chạy).

### T101. Cancel sau khi xóa hoặc sửa grip đường bao phòng mở lại (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: mở lại hai phòng; xóa (`E`) đường bao phòng thứ nhất; ở phòng thứ hai thêm một đỉnh (grip "Add vertex" hoặc `PEDIT`) và kéo đỉnh khác; đổi tên trong cửa sổ; bấm Cancel: phòng thứ nhất hiện lại, phòng thứ hai trở về đúng số đỉnh và hình cũ, cả hai trên `HVAC-ROOM`, tên / m2 / tải và nhãn như trước khi mở lại, không còn gì trên `HVAC-ROOM-DRAFT`. Tự động: `review_reopen_cancel`, `bridge_rooms_reopen_cancel` (chưa chạy).

## Phần 18. `HVACROUTEDRAFT` vẽ lại sau khi chọn lại cổng nối (sửa lỗi 06/12)

### T102. Chọn lại cổng nối rồi chạy lại: bản nháp cũ bị thay hết (AutoCAD 2023 và ZWCAD 2026)
- [x] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú: 06/12 người dùng thử trên AutoCAD 2021 (máy PC): đạt. Bản nháp vẽ trước bản sửa không có handle, phải xóa tay nhánh cũ một lần. Lần chạy chỉ vẽ dây điện hoặc "Pipe end = Insertion point" không dùng cổng nối (đúng thiết kế).

- Các bước và mong đợi: (1) chọn 2-3 dàn cùng model, `HVACROUTEDRAFT`, bấm "Pick ports from a unit...", chọn cổng A, OK, pick đích, Yes: ống nháp tới cổng A. (2) Chạy lại trên CÙNG các dàn, chọn cổng B ở chỗ khác, cùng đích, Yes: dòng lệnh báo "replaced N of an earlier run"; trên `HVAC-DRAFT-REFRIG` / `-DRAIN` chỉ còn ống tới cổng B, không còn nhánh tới cổng A và không có đoạn trục nằm chồng hai lần (chọn một đoạn trục: chỉ một đối tượng). (3) Chạy lại chỉ với MỘT dàn của nhóm: nhánh cũ của dàn đó bị xóa, ống của các dàn còn lại (kể cả đoạn trục chung) vẫn giữ. (4) Bản vẽ có bản nháp vẽ bằng bản cũ (trước 06/12): vẫn thay như trước (các đoạn chạm điểm dàn). Một lần `U` hoàn tác cả lần vẽ.

## Phần 19. Hướng các hàng dàn lạnh, `row_facing` (`docs/UNIT_FACING_PLAN.md`, 06/12)

### T103. Dàn giấu trần nối ống gió, nhiều hàng `Face` / `Back` trong `HVACPLACEUNITS` (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: phòng đủ sâu, family FCU-DUCT, Rows 2 (hoặc nhiều hơn), chọn Row facing. (1) `Face`: hàng 1 như cũ (mặt cấp hướng vào phòng), hàng 2 xoay 180 độ, hai hàng quay mặt cấp vào nhau; khe giữa mép cửa gió cấp của hai hàng đúng 3000 mm khi không đặt Gap across (đặt thì đúng giá trị đó); hàng 3 như hàng 1. (2) `Back`: hàng 1 xoay 180 độ (mặt cấp về phía tường chọn), hàng 2 như cũ, hai lưng quay vào nhau; khe giữa mép cửa gió hồi / cửa gió sau máy đúng 3000 mm; không đặt Wall thì cả nhóm hàng nằm giữa chiều sâu phòng; đặt Wall thì mép cửa gió cấp gần tường cách tường đúng Wall. (3) `Same`: không đổi so với trước. (4) Họ không áp dụng (treo tường, áp trần, đặt sàn) chọn Face / Back: bỏ qua và có ghi chú. Tự động: `units_ducted_rows_face`, `units_ducted_rows_back` (chưa chạy).

### T104. Dàn âm trần với khối mới của template: vị trí, hướng hàng và cổng nối (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) dàn âm trần đặt bằng khối mới (điểm chèn ở giữa cạnh -X, phía ống): thân máy đặt đúng tâm chỗ mong đợi (không lệch 475 mm như khối cũ); bản vẽ còn khối cũ vẫn đặt đúng. (2) Rows 2 + `Back`: trục X của khối (phía ống) quay ngang qua các hàng và xen kẽ, hai hàng cách nhau 3000 mm tính từ thân; hai mặt ống của cặp hàng quay vào nhau; `Face`: mặt ống quay ra ngoài. (3) `HVACROUTEDRAFT`: cổng mặc định của ống gas / ống nước ngưng nằm tại điểm chèn và đi ra phía -X. Tự động: `units_cassette_rows_back`, `routedraft` và `bridge_routes` (cần sinh lại, chưa chạy).

### T105. Cột "Huong" / `set_facing` trong `HVACLOADUNITS` và ô chọn trong hộp thoại (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) `HVACLOADUNITS` với phòng có 2 dàn giấu trần và Rows 2: cột "Huong" (Same / Face / Back) đổi xong thì dàn nháp đặt lại đúng hướng, cột trống = lấy theo cài đặt dự án; (2) hộp thoại `HVACPLACEUNITS` có ô Row facing, giá trị được nhớ lần sau; (3) Commit giữ hướng: gọi lại cửa sổ duyệt (mở lại phòng) thì cột "Huong" còn nguyên và dàn nằm đúng chỗ; (4) AI: `review_edit` op `set_facing` cho cùng kết quả. Tự động: `loadunits_set_facing` (chưa chạy).

## Phần 20. Dây điện qua hai dàn đối xứng (`HVACROUTEDRAFT` + `HVACPOWERWIRE`, 06/12)

### T106. Hai dàn đối diện nhau qua trục: trục ở giữa, móc ngược rồi móc thường (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) hai hoặc bốn dàn xếp thành cặp đối xứng hai bên một hành lang (cùng tọa độ dọc trục), `HVACROUTEDRAFT` chỉ bật Power, Tree mode Best hoặc Trunk: dây nháp trên `HVAC-DRAFT-POWER` là một trục thẳng ở giữa các cặp dàn, mỗi dàn một nhánh thẳng vuông góc, hai nhánh của một cặp gặp trục tại cùng một điểm (chữ thập), không có dàn nào nằm giữa tuyến, không có cảnh báo "crossing(s) of four pipes". Bật cả Refrig / Drain: ống ga và ống nước ngưng vẫn tránh chữ thập như trước. (2) `HVACPOWERWIRE` trên bản nháp đó: tại mỗi chữ thập, dàn bên phải chiều đi của trục được nối trước bằng móc ngược (rời trục trước điểm giao một khoảng bằng kích thước móc, xiên 45 độ vào dàn), dây đi thẳng qua điểm giao sang dàn đối diện, móc thường đưa dây về trục, rồi đi tiếp; hai dàn được đánh số liên tiếp; không có thông báo "joint of 4 wires". (3) Cặp dàn sát nguồn hoặc sát chỗ rẽ trước đó (không đủ chỗ cho móc ngược): dàn đó giữ đoạn hạ thẳng, được khoanh tròn và cảnh báo. Một lần `U` hoàn tác mỗi lệnh. Tự động: test lõi `RouteCoreTests` "power: facing units cross the trunk", `PipeCoreTests` "facing units ..." (đạt).

## Phần 21. Thứ tự phòng và mã phòng theo tầng (`docs/ROOM_ORDER_PLAN.md`, 06/12)

### T107. Khung tầng `HVAC-FLOOR` và mã phòng theo tầng (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: bản vẽ có 2 mặt bằng tầng đặt cạnh nhau theo trục X (cách nhau rất xa). (1) Không vẽ khung: `HVACROOMS`, chọn cả hai mặt bằng, OK: danh sách chia theo tầng, tầng bên trái trước (mã 101, 102, ...), rồi tầng bên phải (201, 202, ...); trong một tầng các phòng đi từng hàng từ trên xuống, mỗi hàng từ trái sang phải, các hàng của hai tầng không xen nhau. (2) Hủy, vẽ trên layer `HVAC-FLOOR` một polyline kín quanh mỗi tầng và một chữ (Text hoặc MText) trong khung: "T3" cho tầng bên trái, "TẦNG 5" cho tầng bên phải, chạy lại: mã là 3xx và 5xx. (3) Hai khung cùng số (hai chữ "T3"): dòng lệnh cảnh báo, khung sau được đánh số theo thứ tự (số nhỏ nhất chưa dùng). (4) Hộp thoại có ô "Floors apart (mm)": đặt 1000 với hai mặt bằng cách nhau 3000 mm và không vẽ khung thì hai tầng; để 4000 thì một tầng. Chạy lại HVACROOMS với ô này đã nhớ. Tự động: lõi `RoomsCoreTests` (đạt).

### T108. Phòng vẽ thêm nằm cạnh phòng gần nó trong danh sách (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: cửa sổ duyệt phòng đang mở (HVACROOMS hoặc HVACREVIEW). (1) Vẽ một polyline kín trên layer `HVAC-ROOM-DRAFT` cạnh một phòng của tầng 1, bấm Refresh: dòng mới có mã tiếp theo còn trống của tầng đó (ví dụ 108 chứ không phải U1) và nằm giữa các phòng gần nó trong danh sách, không nằm cuối. (2) "Add room" với một điểm bên trong phòng và với Polyline: cũng mã theo tầng, vẽ vào tầng 2 thì 2xx. (3) Mã đã có không đổi khi bấm Refresh, xóa phòng hay thêm phòng (mã của phòng đã xóa không được cấp lại trong phiên). (4) Chọn một dòng rồi Refresh hoặc vẽ thêm: dòng vẫn được chọn (theo mã), danh sách sắp lại. (5) Cùng điều đó trong `HVACLOADUNITS`: danh sách theo thứ tự tầng - hàng, dòng chọn vẫn giữ sau Refresh. (6) AI: `review_read` trả các dòng theo thứ tự đó, mỗi dòng có `floor`; `propose_rooms(floor_gap_mm=...)` đổi cách gom tầng.

### T109. Commit đánh số lại theo tầng và giữ mã của phòng đã duyệt trước (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Duyệt một tầng, xóa hai phòng giữa, vẽ thêm một phòng, Commit: mã ghi ra liên tục theo thứ tự danh sách (101, 102, 103, ... không hở) ở polyline `HVAC-ROOM` (xdata `HVACAI_ROOM`) và nhãn (phòng không tên hiện mã mới). (2) Đã có tầng 1 commit trước đó (101-110), mở duyệt tầng 2 trong cùng bản vẽ rồi Commit: mã tầng 2 là 2xx, không đụng 1xx. Duyệt một phòng của tầng 1 (HVACREVIEW trên cả hai tầng mà chỉ sửa tầng 2) vẫn không trùng mã nào còn lại ngoài danh sách duyệt. (3) Dòng lệnh báo "N rooms were renumbered" khi mở lại phòng đã có dàn.

### T110. Mở lại phòng đã Commit rồi Commit: nhãn, tải và dàn theo mã mới (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: bản vẽ có phòng cũ mã kiểu cũ (R1, R2, ... từ phiên trước 06/12) đã có tải (`HVACLOAD`) và dàn đặt (`HVACPLACEUNITS`, kể cả dàn giấu trần có ống mềm, hộp, cửa gió). `HVACREVIEW`, chọn các phòng đó, mở lại, Commit: (1) mã đổi sang 1xx / 2xx theo tầng, nhãn phòng được thay đúng chỗ (không còn nhãn cũ, nhãn mới có kW), polyline giữ nguyên handle; (2) `HVACAI_LOAD` giữ nguyên (kW chỉ đổi nếu sửa đường bao); (3) chọn một dàn và một bộ phận cửa gió / ống mềm của nó bằng `LIST` hoặc `HVACQTO`: dữ liệu mở rộng `HVACAI_PLACED` / `HVACAI_UNITPART` mang mã phòng mới (`HVACQTO` vẫn đếm đủ dàn và phụ kiện); (4) mở `HVACLOADUNITS` trên các phòng: dàn vẫn thuộc đúng phòng, cột phòng hiện mã mới; (5) đổi hai mã chéo nhau (phòng trên đổi chỗ phòng dưới): dàn của từng phòng vẫn đi theo phòng của nó. Một lần `U` hoàn tác cả Commit (mã, nhãn, dàn).

### T111. Chạy `HVACROOMS` từng tầng một, không vẽ khung: tầng sau là 2xx, không trùng mã (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: bản vẽ có 2 mặt bằng tầng đặt cạnh nhau theo trục X (cách nhau rất xa), chưa có layer `HVAC-FLOOR`, không vẽ khung. (1) `HVACROOMS`: ngay khi chạy lệnh, layer `HVAC-FLOOR` được tạo (màu 30, không in), không có đối tượng nào được vẽ lên nó; `HVACREVIEW` cũng tạo layer này khi bản vẽ chưa có. (2) Chọn chỉ tầng bên trái, duyệt, Commit: mã 101, 102, ... (3) `HVACROOMS` lần nữa, chọn chỉ tầng bên phải: ngay trong cửa sổ duyệt các phòng đã mang mã 201, 202, ... (không phải 101 hay 111), cột tầng là 2; vẽ thêm một phòng ở tầng phải: mã 2xx; Commit: vẫn 201, 202, ..., tầng trái giữ 101, 102, ... (4) Lặp lại (2)-(3) với tùy chọn "quick" (Yes/No) trong hộp thoại: tầng phải ra 201, ...; không có mã nào của tầng phải trùng mã tầng trái (kiểm bằng `LIST` hoặc `HVACLOADUNITS` trên cả hai tầng). (5) Chạy lại `HVACROOMS` trên tầng trái (thay phòng cũ trong vùng chọn): lại ra 101, ... (mã của phòng bị thay được dùng lại), tầng phải không đổi. (6) Bản vẽ cũ có phòng mã R1, R2, ... ở tầng trái: chạy tầng phải ra 201, ...; phòng mới vẽ cạnh tầng trái ra 1xx. (7) AI: `propose_rooms` chỉ trên tầng phải (review=true và review=false) cũng ra 2xx. (8) `HVACLOADUNITS` chỉ chọn các phòng 2xx: cột tầng hiện 2 (không phải 1). Tự động: lõi `RoomsCoreTests` "floors O5" (đạt).

### T112. Mở lại phòng R1 khi bản vẽ có hai phòng cùng mã R1: chỉ dàn của phòng đó đổi mã (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: bản vẽ cũ có hai phòng cùng mã R1 (hai lần `HVACROOMS` trước 06/12, hai tầng khác nhau), mỗi phòng có dàn đặt (`HVACPLACEUNITS`, kể cả dàn giấu trần có hộp, cửa gió, ống mềm). `HVACREVIEW`, chọn chỉ một phòng R1, mở lại, Commit: (1) phòng đó đổi sang mã theo tầng (1xx hoặc 2xx), dòng lệnh báo số đối tượng dàn được cập nhật; (2) `LIST` một dàn và một bộ phận của phòng đó: `HVACAI_PLACED` / `HVACAI_UNITPART` mang mã mới; (3) dàn và bộ phận của phòng R1 kia vẫn mang R1; (4) phòng có mã duy nhất (ví dụ R2) mở lại vẫn đổi mã cho mọi dàn của nó như trước. Một lần `U` hoàn tác cả Commit. Tự động: lõi `RoomsCoreTests` "unit ids of a reopened room when two rooms share its old id" (đạt).

### T113. Cuộn danh sách giữ nguyên sau khi sửa một dòng cuối danh sách (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: mở `HVACREVIEW` và `HVACLOADUNITS` với nhiều phòng (đủ để có thanh cuộn). Cuộn xuống cuối danh sách (và sang phải trong `HVACLOADUNITS`), sửa một ô của dòng gần cuối (tên, loại, W/m², số dàn, ...): sau khi sửa, bảng giữ nguyên vị trí cuộn (không nhảy về đầu), dòng vừa sửa vẫn nhìn thấy và vẫn được chọn. Lặp lại khi đổi bộ lọc hoặc khi AI sửa dòng đó bằng `review_edit`: dòng được chọn vẫn nằm trong khung nhìn.

### T114. Sửa nhiều dòng cùng lúc trong `HVACLOADUNITS` (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: mở `HVACLOADUNITS` với ít nhất bốn phòng, trong đó có một phòng không làm lạnh (WC, các ô Wall / Huong chỉ đọc). Chọn nhiều dòng bằng Shift và bằng Ctrl (có cả dòng WC). (1) Bấm chuột trái (không giữ Shift / Ctrl) vào ô Wall của một dòng đang được chọn: vùng chọn giữ nguyên, ô vào chế độ sửa; gõ 500, Enter: mọi dòng được chọn có Wall 500 (in đậm), dòng WC bỏ qua, dòng trạng thái báo "Edited X rows, skipped Y."; vùng chọn vẫn giữ sau khi bảng nạp lại. (2) Bấm vào ô Family rồi ô Huong (danh sách) của một dòng đang chọn: danh sách mở ngay, chọn một giá trị: mọi dòng được chọn đổi theo. (3) Làm lại bằng F2 trên ô hiện hành (không dùng chuột). (4) Esc khi đang sửa: không dòng nào đổi. (5) Một lần `U` hoàn tác cả lô (mọi dòng về giá trị cũ, dàn về chỗ cũ). (6) Bấm vào một dòng chưa được chọn, hoặc vào cột Room / m2 / kW: chỉ chọn một dòng như trước. Tự động: ReviewSpike "D1 multi" (AutoCAD 2024 headless, đạt; phần ô chỉ đọc và vùng chọn chạy trong bộ ZWCAD `palette`).

### T115. `HVACDUCTLINE` tính theo lưu lượng: cửa gió nằm dưới đường ống thẳng (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: vẽ một đường pline thẳng dài (khoảng 10 m) đi qua 2-3 block cửa gió (tên block chứa diffuser / linear / grill), mỗi cửa gió cách đường ống không quá 400 mm, không tách nhánh. Chạy `HVACDUCTLINE`, chọn tính theo lưu lượng, chọn đầu quạt. (1) Bảng sizing có thêm các dòng cửa gió "inline" (ngoài dòng đầu cuối), mỗi dòng đọc được lưu lượng từ block; (2) sau khi Apply, ống giảm cỡ sau mỗi cửa gió theo lưu lượng còn lại; (3) côn thu bắt đầu cách mép hạ lưu của cửa gió 50 mm (không nằm dưới cửa gió); (4) cửa gió cách ống quá 400 mm hoặc gần đầu cuối ống không tạo dòng inline.

### T116. `HVACDUCTLINE`: nhánh rẽ vuông trên ống chính có giảm cỡ (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: ống chính giảm cỡ ngay sau nhánh rẽ vuông (ví dụ 600 xuống 400, nhánh 300). (1) Côn thu bắt đầu sau mép hạ lưu của chân rẽ cộng 50 mm, không chồng lên chân rẽ; (2) nếu đoạn ống sau nút quá ngắn thì côn giữ tại nút và dòng lệnh / báo cáo có cảnh báo "stays at the node"; (3) nếu chân rẽ quá gần cút phía trước (không đủ đoạn thẳng thượng lưu) thì có cảnh báo "does not fit on the main before it" tại điểm rẽ, hình học không đổi.

### T117. `HVACDUCTLINE` với tuỳ chọn "Ống mềm tới cửa gió" (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: chạy `HVACDUCTLINE` trên mạng đường đơn có vài đầu cuối (một đầu có đoạn thẳng cuối dài, một đầu có đoạn thẳng cuối ngắn hơn L, một đầu dưới 300 mm), bật "Ống mềm tới cửa gió", L = 1500, thử ở cả ba chế độ kích thước (theo tag, một cỡ, tính theo lưu lượng). (1) Mỗi đầu cuối có ống mềm zigzag dài L (đoạn thẳng cuối ngắn hơn L thì cả đoạn là ống mềm; dưới 300 mm thì giữ ống cứng và có cảnh báo tại điểm đó); (2) không có phụ kiện ở chỗ nối ống cứng - ống mềm, ống mềm cùng layer với ống; (3) chế độ tính theo lưu lượng: bảng sizing có cột Flex D (chỉ các dòng đầu cuối), sửa được, ô sửa tay có dấu hiệu khác; Apply thì ống mềm có đường kính theo cột; đầu cuối không có lưu lượng dùng đường kính trong hộp thoại; (4) preview hiện ống mềm màu magenta; (5) `HVACQTO` đếm chiều dài ống mềm; (6) một lần `U` hoàn tác cả lệnh (ống cứng và ống mềm). Tắt tuỳ chọn: kết quả giống trước đây. Tự động: lõi `DuctCoreTests` (`DuctLineFlexTests`, đạt).

## Phần 22. Khoảng cách lưng-lưng `gap_back_mm`, ẩn cột và tổng kW (`docs/UNIT_BACKGAP_PLAN.md`, 08/12)

### T118. Ô "Back gap" trong hộp thoại `HVACPLACEUNITS`: 2 hàng lưng-lưng (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: chọn một phòng lớn, chạy `HVACPLACEUNITS`, họ dàn ống gió (FCU-DUCT), 2 hàng, hướng hàng "back". Nhập "Back gap mm" = 4000. Hai hàng quay lưng vào nhau, khoảng cách giữa hai hàng là 4000 mm, đo ở phần cứng gần nhau nhất: mép sau thân dàn hoặc mép cửa gió hồi phía sau (cái nào gần hàng kia hơn). Để 0 (chưa đặt): khoảng cách như trước (Gap W). Lặp lại với họ cassette (FCU-CAS): bước hàng theo Gap B.

### T119. Gap B chỉ thay Gap W ở cặp lưng-lưng; 3-4 hàng hướng "face" (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: dàn ống gió, 3 rồi 4 hàng, hướng "face", Gap W = 3000, Gap B = 4000. Chỉ các cặp hàng có hai lưng đối nhau dùng Gap B; các cặp còn lại (hai mặt thổi đối nhau) vẫn dùng Gap W. Khi không có cặp lưng-lưng nào (hướng "same" hoặc chỉ một hàng): Gap B không tác dụng và dòng báo / ghi chú nói rõ điều đó.

### T120. Cột "Gap B" và thao tác trong `HVACLOADUNITS`, AI `set_gap_back` (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: mở `HVACLOADUNITS`, chọn 2 hàng, Huong = back, sửa ô Gap B = 4000 (hợp lệ 0 hoặc 300-10000; giá trị khác bị từ chối): dàn vẽ lại với khoảng cách 4000, sửa nhiều dòng cùng lúc được. Commit rồi mở lại: Gap B còn nguyên. Nhờ AI sửa bằng `review_edit` op `set_gap_back`: ô đổi, `review_read` có `gap_back_mm`.

### T121. Menu chuột phải ở tiêu đề cột `HVACLOADUNITS` (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: bấm chuột phải lên tiêu đề cột: menu liệt kê các cột có thể ẩn, KHÔNG có key, Room, Warnings. Bỏ dấu một cột: cột ẩn; đặt lại dấu: cột hiện; menu vẫn mở khi đang đánh dấu. "Hien tat ca" hiện lại mọi cột và đóng menu. Sửa ô và Commit vẫn chạy bình thường khi có cột ẩn.

### T122. Cột ẩn được nhớ sau khi khởi động lại CAD (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: ẩn vài cột (ví dụ Wall, Gap B), đóng cửa sổ, thoát hẳn CAD, mở lại và chạy `HVACLOADUNITS`: các cột đó vẫn ẩn (lưu ở `HVACLOADUNITS.settings`). "Hien tat ca" rồi khởi động lại: mọi cột hiện.

### T123. Cột "Tong kW" cập nhật khi sửa model / số dàn / họ (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: cột "Tong kW" (chỉ đọc, sau cột Units) bằng kW một dàn x số dàn, một chữ số thập phân; trống khi chưa chọn model, phòng bị bỏ qua hoặc không làm lạnh. Đổi model, đổi số dàn, đổi họ: Tong kW cập nhật ngay, kể cả sửa nhiều dòng.

### T124. Ẩn cột của ô hiện hành và AI sửa cột ẩn (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) bấm vào một ô (ô hiện hành) rồi ẩn đúng cột chứa ô đó, cả khi đang chọn nhiều dòng: không có lỗi hay ngoại lệ, bảng vẫn dùng được. (2) Ẩn cột Family rồi nhờ AI `review_edit` đổi họ của một phòng: AI vẫn sửa được, dàn đổi theo; hiện lại cột thì thấy giá trị mới.

## Phần 23. Ống ra khỏi cổng đúng hướng (`HVACROUTEDRAFT`, 10/12)

### T126. Đoạn ra thẳng 500 mm và đi vòng qua dàn (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: vài dàn `FCU-16 kW` và `FCU-7.1 kW` đã chọn cổng ga và nước ngưng (ống ra theo -X của block), có dàn xoay 90 độ và dàn lật; tích cả Refrigerant và Drain.
- Các bước và mong đợi: (1) bấm đích ở phía SAU dàn (ngược hướng ra), bản vẽ có phòng `HVAC-ROOM`, kiểu "Along corridors": ống ga và nước ngưng ra thẳng ít nhất 500 mm theo hướng đã chọn rồi vòng qua bên cạnh dàn, không chạy xuyên thân dàn, không có khấc nhỏ ngay sau cổng. (2) Lặp lại với ba kiểu còn lại và trên bản vẽ không có phòng: hướng ra vẫn đúng. (3) Đích ở phía trước và bên cạnh: không có đoạn vòng thừa. (4) Đổi ô "Straight pipe out of a port (mm)" thành 800: đoạn ra dài hơn, lần chạy sau vẫn nhớ 800; chọn "Insertion point" thì ô này mờ đi. (5) Hai dàn quay mặt vào nhau cách khoảng 600 mm: đoạn ra ngắn lại nhưng đúng hướng, command line có cảnh báo "less than 500 mm of straight pipe", bản xem trước có vòng tròn đỏ ở cổng. (6) Chạy `HVACREFRIG` và `HVACDRAIN` trên bản nháp: đoạn ra còn giữ hướng.

### T127. Trục chính chọn hoặc vẽ bằng tay (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: vài dàn lạnh ở hai bên hành lang, có hai dàn đối diện nhau và một dàn quay lưng vào hành lang; một LINE và một polyline chữ L vẽ dọc hành lang.
- Các bước và mong đợi: (1) `HVACROUTEDRAFT`, "Tree mode" = "Along a trunk line I pick or draw": ô "Trunk direction" và các ô chi phí hành lang mờ đi. OK, bấm polyline chữ L gần đầu ống đứng: bản xem trước có trục đúng theo đường, dàn nối vuông góc vào trục, đuôi trục sau dàn cuối bị cắt, câu hỏi có "erase the picked trunk line". (2) Trả lời No: đường gốc còn nguyên. Chạy lại, Yes: đường gốc mất, `U` một lần trả lại đường gốc và xóa bản nháp. (3) Gõ `D` (Draw): vẽ 3-4 điểm, đường màu vàng chạy theo chuột và luôn ngang / dọc, bắt điểm (osnap) dùng được, `U` lùi một điểm, Enter kết thúc; vẽ quay ngược lại đường vừa vẽ thì bị từ chối và vẽ tiếp được. (4) Bấm đường có cung tròn, đường xiên quá 10 độ, đường khép kín: có thông báo và hỏi lại. (5) Tích "Pick or draw a separate trunk for the drain": lệnh hỏi thêm trục nước ngưng. (6) UCS xoay: bấm gần đầu nào thì đầu đó là gốc. (7) Đường gốc trên layer khóa: bản nháp vẫn vẽ, đường gốc giữ lại và có thông báo. (8) Chạy `HVACREFRIG` trên bản nháp: có bộ chia ga tại các điểm nối. Trên ZWCAD: bản nháp không biến mất khi hộp thoại của `HVACREFRIG` mở và lệnh không báo "stopped" (lỗi đã sửa 12/12).

## Phần 24. `HVACDUCTLINE`: nhánh lệch nhau, nhãn cỡ, nối tiếp ống cũ (`docs/DUCTLINE_OFFSET_PLAN.md`, 10/12)

### T128. Hai nhánh hai bên lệch nhau (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: mạng nét đơn từng báo lỗi "Segment 4 is too short ... 102 mm between points, 325 mm needed"; nếu không còn thì vẽ ống chính dài có các cặp nhánh hai bên lệch nhau khoảng 60, 100, 200 và 500 mm.
- Các bước và mong đợi: `HVACDUCTLINE`, tính theo lưu lượng. Không còn tuyến đỏ ở chỗ nhánh lệch; ống chính giữ cỡ lớn qua cả cặp nhánh rồi mới có côn, côn không đè lên tap; mỗi nhánh thẳng đúng nét đã vẽ, không bị xiên. Dòng lệnh có câu "keeps ... instead of ..." ở các chỗ đó.

### T129. Nhãn chỉ ghi cỡ ống (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Chế độ tính theo lưu lượng, hộp thoại thứ hai: tích "Label the ducts...", "Label text" = "Size only": nhãn là `500x400`, mỗi đoạn thẳng cùng cỡ một nhãn. (2) Chọn "Size and airflow": nhãn `500x400 / 3600 CMH` như trước. (3) Chế độ tag hoặc một cỡ: tích "Label the duct sizes" ở hộp thoại đầu thì có nhãn cỡ; bỏ tích thì không có nhãn. Chọn chế độ tính theo lưu lượng thì ô này mờ đi. Lần chạy sau vẫn nhớ lựa chọn.

### T130. Vẽ tiếp từ ống đã có (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: một ống đã vẽ, đầu cuối còn trống; các nét mới bắt đầu gần đầu ống đó, lệch ngang khoảng 50-100 mm, có nhánh và có chỗ rẽ.
- Các bước và mong đợi: (1) `HVACDUCTLINE` với các nét mới, bấm gần đầu nét: preview có ống mới trùng tâm ống cũ và sát mặt ống; các nhánh giữ nguyên đường. (2) Cỡ khác ống cũ: có côn đều hai bên ngay mặt nối. (3) `U` một lần: ống mới mất, ống cũ không đổi. (4) Bỏ tích "Continue an existing duct at the start": ống mới nằm đúng nét vẽ. (5) Thử khi UCS đang xoay.

## Phần 25. Cụm dàn nóng nhiều module của `HVACPLACEODU` (11/12)

### T131. `HVACPLACEODU` 26-60 HP: cụm module, `Replace`, cụm đã copy (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Chọn các dàn lạnh có tổng index khoảng 940: hộp thoại đề xuất 40 HP, hiện "total index ... = ... kW", "40 HP (index 1000, 112.0 kW)" và hai block `ODU-20 HP + ODU-20 HP`; danh sách HP chỉ có số chẵn 6-60 (gõ 4 hoặc 5 thì lấy cỡ mặc định). (2) Preview vẽ khung từng module, `Rotate90` xoay cả cụm quanh điểm giữa cạnh trên của cụm; Yes: 2 block `ODU-20 HP` cách nhau 200 mm, mép trên thẳng hàng, một nhãn "ODU-40 HP (20+20)" bên phải module cuối; một lần `U` mất cả cụm và nhãn. (3) Tổng index khoảng 1480: 60 HP = 3 block `ODU-20 HP`, một nhãn. (4) `Replace`, bấm vào module THỨ HAI của cụm 40 HP, Enter giữ vị trí: cả cụm cũ và nhãn cũ mất, cụm mới nằm đúng chỗ cũ. (5) `COPY` cả cụm kèm nhãn sang bên cạnh rồi `Replace` bản copy: bản gốc và nhãn gốc còn nguyên; làm ngược lại (thay bản gốc) thì bản copy còn nguyên. (6) `HVACQTO` trên cụm 40 HP: đếm 2 `ODU-20 HP`, không có dòng 24 HP hay 40 HP. (7) `HVACRISER`, bấm vào module bất kỳ: báo "Outdoor unit: 40 HP". Tự động: `OduRiserCoreTests`, `OduRiserCoreTests/Acad` (ghi, thay, copy; chưa chạy trên ZWCAD). (8) Chọn dàn lạnh 5.0 kW (không phải công suất danh định): được tính là index 50 (làm tròn lên, danh định 5.6 kW) và có ghi chú "rounded up to index 50"; 4 dàn 5.0 kW cho tổng index 200 và 8 HP.

## Phần 26. `HVACDUCTLINE`: chân rẽ ống tròn, khổ ống chẵn trăm, kéo thẳng hàng (`docs/DUCTLINE_SHOE_PLAN.md`, 11/12)

### T132. Chân rẽ cho ống tròn (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: `HVACDUCTLINE` bật "Flexible duct to diffusers", L 1000; trục có nhánh ngắn (dưới 1 m), một nhánh ngắn vẽ xiên, cuối trục là T hai bên.
- Các bước và mong đợi: (1) Nhánh ngắn: chân rẽ 45° đúng bằng đường kính ống mềm, ống mềm đi thẳng từ miệng chân rẽ. (2) Nhánh xiên: chân rẽ vuông góc với trục, ống mềm uốn tới đúng tâm miệng gió. (3) Cuối trục: trục dài qua T khoảng 100 mm, hai bên đều có chân rẽ. (4) `HVACDUCT` vẽ nhánh `Round` từ thành ống chữ nhật: chân rẽ 45°; từ ống tròn: vẫn là miệng côn.

### T133. Khổ ống chẵn trăm (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) `HVACDUCTLINE` chế độ tính từ lưu lượng: hộp thoại có "Duct size step (rectangular)" = 100 mm; bảng cỡ không còn 250, 350, 450. (2) Đổi sang 50 mm: có lại cỡ lẻ 50; lần chạy sau nhớ lựa chọn. (3) Gõ tay 350x300 trong bảng: giữ nguyên. (4) `HVACMEPRISER` ống gió: cỡ cũng chẵn trăm.

### T134. Kéo các đoạn về một đường tâm (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Trục vẽ bằng hai line nối tiếp lệch nhau 60 mm, có nhánh: ống vẽ ra thẳng một đường theo đoạn phía quạt, nhánh giữ nguyên đường, dòng lệnh báo "put on one centre line". (2) Lệch 200 mm có đoạn nối: giữ đúng nét vẽ. (3) Đầu ống mềm vẫn đúng tâm miệng gió.

## Phần 27. Đầu ống mềm phẳng và van VCD ở nhánh (`docs/DUCTLINE_VCD_PLAN.md`, 11/12)

### T135. `HVACFLEXDUCT`: đầu cuối phẳng (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Gõ `F` (Flat) lúc lệnh hỏi điểm đầu hoặc điểm tiếp theo: dòng lệnh ghi "flat end", hình xem trước có cạnh thẳng ở cả hai đầu, nằm đúng hai đầu đường (từ 16/12, xem T150). (2) Gõ `R` (Round): trở lại đầu tròn. (3) Gõ `END` khi đang hỏi điểm: vẫn là bắt điểm cuối. (4) Chế độ `Line` với Flat: ống theo nét vẽ, đầu cuối phẳng. (5) Chạy lại lệnh: nhớ lựa chọn trước. (6) `HVACQTO`: chiều dài bằng đúng chiều dài đường, từ cạnh này tới cạnh kia.

### T136. `HVACDUCTLINE`: van VCD ở mọi nhánh (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Tích "Volume damper (VCD) at every branch": hình xem trước có van màu vàng ngay sau mỗi chân rẽ. (2) Yes: block `VCD ...` đúng cỡ nhánh, đúng layer ống, ống cứng hoặc ống mềm bắt đầu sau van; nhánh con cũng có van; miệng gió nằm trên ống không có van. (3) Nhánh quá ngắn: vẽ không van, dòng lệnh báo vị trí. (4) `HVACQTO`: số van theo từng cỡ. (5) `U` một lần: mất hết. (6) Bỏ tích: như trước.

### T137. `HVACDUCTLINE`: đầu ống mềm phẳng (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Ô "Flat ends, exactly on the ends of the line ..." mờ khi chưa tích "Flexible duct to diffusers". (2) Tích cả hai: mọi ống mềm có đầu phẳng ở miệng gió. (3) Lần chạy sau nhớ lựa chọn; `HVACFLEXDUCT` không bị đổi theo.

### T138. `HVACPOWERWIRE`: cặp dàn đối diện ở cuối trục, chữ T (AutoCAD 2023 và ZWCAD 2026, `docs/POWER_CROSS_PLAN.md`)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Bản nháp có cặp dàn đối diện ở cuối trục (chữ T): dàn bên phải chiều đi của trục nối bằng móc ngược, dây chạy thẳng qua điểm nối xuống dàn bên kia và kết thúc tuyến (không có dàn cuối trục, không ghi chú cắt đầu thừa). (2) Thiếu chỗ cho móc (nhánh phải ngắn hoặc trục trước điểm nối ngắn): dàn bên phải là nhánh thả có cảnh báo, cả hai dàn vẫn có dây. (3) Không còn dàn nào bị mất dây, kể cả đoạn cuối ngắn rẽ ngang ở nút cuối (giữ làm nhánh thả, có cảnh báo).

### T139. `HVACROUTEDRAFT` power: cặp dàn đối diện lệch nhau 0-300 mm, một chữ thập (AutoCAD 2023 và ZWCAD 2026, `docs/POWER_CROSS_PLAN.md`)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) `HVACROUTEDRAFT`, chỉ bật Power; thử chế độ Corridor (bản vẽ có phòng) và Trunk / Line. (2) Các cặp dàn hai bên hành lang lệch nhau 0-300 mm dọc trục: dây nháp là một trục thẳng, mỗi cặp một chữ thập tại điểm giữa, hai nhánh thẳng vuông góc với trục, đầu dây nằm trong thân dàn (lệch điểm chèn d/2); cặp ở cuối trục thành chữ T. (3) Cặp lệch hơn giá trị "Power: facing units cross within (mm)" trong hộp thoại thì vẫn hai chữ T riêng. (4) Đổi giá trị trong hộp thoại (0, 500): kết quả đổi theo (0 chỉ nối cặp thẳng hàng tuyệt đối). (5) `HVACPOWERWIRE` trên bản nháp nối đủ mọi dàn, không cảnh báo. (6) Ống gas và ống nước ngưng (cùng bản vẽ) không đổi so với trước.

### T141. `HVACPOWERWIRE`: móc dây trên nhánh gấp khúc (AutoCAD 2023 và ZWCAD 2026, `docs/POWER_BENT_PLAN.md`)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) `HVACPOWERWIRE` trên bản sao `TMB_DHTG.dwg` (bản nháp trên layer `HVAC-DRAFT-POWER`): U1 có móc chạy theo nhánh chữ L, không còn cảnh báo "its branch has a bend". (2) Đoạn đi lên song song với nhánh, cách nhánh 300 mm, nằm về phía trục đi tiếp; đoạn xiên 45 độ ở ngay dàn (trên đoạn ngang đi vào dàn). (3) Chữ cáp nằm cạnh đoạn đi lên chạm trục, phía ngoài móc. (4) Nhánh gấp khúc có một đoạn quá ngắn (ví dụ đoạn đầu chỉ 320 mm rồi rẽ về phía trục đi tiếp): vẫn là nhánh thả, có cảnh báo "leg ... too short for the hook beside it". (5) `U` một lần: mất hết.
- Đã kiểm tự động: `PipeCoreTests` "bent branch: ..." (chữ L của bản vẽ theo tọa độ thật, bốn trường hợp trục).

## Phần 28. Họ dàn lạnh thứ 10 `FCU-CES` (VRV áp trần, 12/12)

### T140. `FCU-CES` trong `HVACPLACEUNITS`, `HVACLOADUNITS` và `HVACQTO` (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: bản sao `TPL` mới (có các block `FCU-CES-3.6 / 7.1 / 11.2 / 14.1 / 15.5 kW`), vài phòng `HVAC-ROOM` đã có tải (`HVACLOAD`), một phòng ngủ giáp WC.
- Các bước và mong đợi: (1) `HVACPLACEUNITS`: ô "Unit block" và cột "Family" có `FCU-CES` ngay sau `FCU-DUCT`; ô "Largest unit" mờ khi chọn `FCU-CES` (họ này dùng mọi model). (2) Chọn `FCU-CES` cho phòng ngủ, OK, xem preview, Yes: block `FCU-CES-n kW` thật của bản mẫu (không phải khung chữ X tạm), lưng máy quay về tường giáp WC, mặt máy quay vào phòng, cách tường 2000 mm như `IU-AP-TRAN` (phòng nông hơn thì sát lại, có cảnh báo); ô "Wall mm" = 0 thì lưng máy sát tường. Phòng tải 12-14,5 kW chọn 14.1 kW, 14,6-15,5 kW chọn 15.5 kW. (3) `HVACLOADUNITS`: đổi Family của một dòng sang `FCU-CES`: dàn nháp đổi thành `FCU-CES`; cột Model liệt kê đúng 3.6, 7.1, 11.2, 14.1, 15.5 kW; ghim 15.5 kW, Commit: block `FCU-CES-15.5 kW`, `HVACAI_PLACED` có chỉ số 140. (4) `HVACQTO` trên các dàn vừa đặt: dòng "Dàn lạnh VRV áp trần Inverter n kW", đơn vị "bộ", nằm cùng nhóm các dàn lạnh, đếm đúng số. (5) `HVACROUTEDRAFT` chế độ "Connection port of the block": ống gas / nước ngưng dừng đúng điểm chèn (giữa cạnh lưng, đây là GIẢ ĐỊNH), không có đoạn thẳng 500 mm ra khỏi cổng; bảng quy tắc cổng có dòng `FCU-CES` (máy đã lưu bảng quy tắc riêng thì phải tự thêm dòng này). `U` một lần hủy mỗi lệnh.
- Đã kiểm tự động: catalog, chọn theo kW, ghim theo chỉ số, đặt dựa lưng (`UnitCoreTests`, `LoadCoreTests`), mô tả `HVACQTO` (`HvacQtoCoreTests`), quy tắc cổng (`RouteCoreTests`), kịch bản `units_ceiling_vrv` (hai CAD, kèm `HVACQTO`).

## Phần 29. `HVACDUCTLINE`: ống tròn trước ống mềm, một block cho mỗi đoạn thẳng cùng cỡ (`docs/DUCTLINE_ROUND_PLAN.md`, 14/12)

### T142. `HVACDUCTLINE`: ống tròn cho cả nhánh trước ống mềm (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Ô "Round ducts for the whole branch before the flexible duct ..." mờ khi chưa tích "Flexible duct to diffusers" hoặc khi chế độ cỡ không phải Calculate; tích cả ba thì ô sáng, lần chạy sau nhớ lựa chọn. (2) Trục chữ nhật có nhánh vuông góc và đầu trục đi tiếp, có lưu lượng ở các đầu: bảng cỡ ghi cỡ `D<n>` cho mọi đoạn từ chỗ rời trục tới ống mềm, qua cả các co (từ 16/12; tính như ống mềm, giới hạn vận tốc đoạn cuối End 3 m/s; ví dụ 600 CMH cấp: D300 (dãy 50 mm từ 14/12, trước là D315), bằng cột Flex D), các đoạn khác vẫn chữ nhật; gõ một số trơn (ví dụ 350) vào dòng đó là đường kính; gõ 300x200 thì đoạn đó vẽ chữ nhật. (3) Yes: cả nhánh là các block `Round D<n>`, trên trục có côn chuyển chữ nhật sang tròn trước nó, nhánh tròn bắt vào trục bằng chân rẽ 45°, ống mềm nối tiếp ở đầu. (4) Đầu trục rất ngắn sau nhánh hoặc co (không đủ chỗ cho côn chuyển): đoạn đó giữ cỡ chữ nhật, dòng lệnh báo "The last duct before the flexible duct at (x, y) is too short for the transition to D...: it stays ...". (5) `HVACQTO`: ống tròn có dòng `Ø<n> mm` trong phụ lục ống gió. (6) `U` một lần: mất hết. (7) Copilot `propose_ductline`: không có tùy chọn này, ống vẽ như khi bỏ tích.
- Đã kiểm tự động: `DuctLineFlexTests` (RoundLast, RoundLastTooShort), kịch bản `ductline_round_last` (AutoCAD, kèm `HVACQTO`).

### T143. `HVACDUCTLINE`: trục thẳng cùng cỡ là một block (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Trục thẳng từ quạt có vài nhánh, cùng một cỡ (chế độ cỡ cố định, hoặc Calculate với đoạn sau nhánh giữ cỡ cũ): trục là MỘT block `REC_...` từ quạt qua các chân rẽ tới co / côn thu / đầu ống, không bị cắt ở mỗi nhánh; grip kéo dài của block ở đúng đầu. (2) Trục vẽ bằng hai line nối tiếp thẳng hàng: vẫn một block. (3) Chỗ đổi cỡ: vẫn tách và có côn thu. (4) `HVACDUCTCHECK` trên block nối: đọc lưu lượng của đoạn đầu (phía quạt), không hỏi lại lưu lượng. (5) `HVACQTO`: tổng chiều dài không đổi so với trước.
- Đã kiểm tự động: `DuctLineFlexTests` (JoinedStraights), các kịch bản `ductline*`, `bridge_ductline*`, `ductcheck` (AutoCAD).

## Phần 30. Sửa nhiều dòng cùng lúc trong các bảng cỡ, ống tròn bước 50 mm (`docs/SIZING_TABLE_EDIT_PLAN.md`, 14/12)

### T144. Bảng cỡ của `HVACDUCTLINE` (chế độ Calculate): sửa nhiều dòng cùng lúc (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: một mạng single-line có ít nhất 4 đoạn và 3 đầu cuối, trong đó có một cửa gió nằm trên đường (inline); tích "Flexible duct to diffusers" và "Round ducts for the whole branch before the flexible duct", chế độ cỡ Calculate.
- Các bước và mong đợi: (1) Bên bảng đoạn ống, chọn 3 dòng bằng Shift, gõ `500x300` Enter: cả 3 dòng thành 500x300 có dấu bút chì, một lần tính lại, dòng trạng thái cạnh nút báo "Edited 3 rows, skipped 0.", vùng chọn vẫn giữ (Enter không nhảy xuống dòng dưới). (2) Ctrl chọn một dòng tròn (D...) và một dòng chữ nhật, gõ `300` Enter: chỉ dòng tròn thành D300, báo "Edited 1 rows, skipped 1."; gõ `D250` thì cả hai dòng thành D250. (3) Bên bảng đầu cuối, chọn cả các dòng (có dòng inline), cột Flow gõ `800` Enter: mọi dòng 800, cột Source thành "typed" ở dòng chưa có nguồn; cột Flex D gõ `250` Enter: các dòng lá thành 250, dòng inline bỏ qua ("skipped 1"). (4) Ô để trống rồi Enter: Size về Auto, Flex D về giá trị tính, Flow xoá. (5) Đang sửa thì Esc: không dòng nào đổi. Gõ chữ sai (ví dụ `abc`): không đổi gì, dòng trạng thái báo "Not a valid value ...". (6) Có nhiều dòng đang chọn, bấm chuột trái (không giữ Shift / Ctrl) vào ô Size của một dòng đang chọn: vùng chọn giữ nguyên và ô vào chế độ sửa; bấm vào một dòng CHƯA chọn: chỉ chọn dòng đó như trước. (7) Preview trong CAD: các dòng đang chọn hiện màu trắng, đúng sau mỗi lần sửa. (8) Apply: bản vẽ đúng với bảng.
- Đã kiểm tự động: `DuctNetworkSizingTests` (TableEdit: dòng tròn / chữ nhật, inline, trống, chữ sai). Phần bấm chuột, Enter, Esc chỉ thử tay được.

### T145. Bảng cỡ của `HVACWATERSIZE`: sửa nhiều dòng cùng lúc (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Bên bảng đầu cuối, Shift chọn 3 dòng, cột Load gõ `15` Enter: cả 3 dòng 15 kW, Source "typed", báo "Edited 3 rows, skipped 0."; gõ `6.3 LPM` thì đổi ra kW cho cả 3 dòng; ô trống thì xoá tải. (2) Bên bảng đoạn ống, Ctrl chọn 2 dòng, cột Size gõ `DN50` (hoặc `50`) Enter: cả 2 dòng DN50 có bút chì; gõ `DN47` hoặc `abc`: không đổi gì; ô trống: về cỡ tính. (3) Esc khi đang sửa: không đổi. (4) Bấm chuột vào ô Size của dòng đang chọn giữ vùng chọn; bấm dòng chưa chọn chỉ chọn dòng đó. (5) Apply: ống chuyển đúng layer `EIA_1 ... DN<n>`.
- Đã kiểm tự động: `WaterNetworkTests` (table edit).

### T146. Bảng tầng của `HVACMEPRISER`: chọn nhiều ô của một cột (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: ống gió đứng 4 tầng. (1) Shift chọn ô Height của 3 tầng, gõ `4200` Enter: cả 3 tầng 4200, báo "Edited 3 rows, skipped 0.", vùng chọn giữ. (2) Ctrl chọn ô Airflow của tầng 1 và tầng 3, gõ `1200` Enter: cả hai 1200, Source "typed"; ô trống: xoá nhu cầu. (3) Chọn ô Size của 2 tầng, gõ `500x400`: cả hai có bút chì; ô trống: về cỡ tính; gõ `D300` hoặc `abc`: không đổi gì ("Not a valid value ..."). (4) Chọn lẫn ô của hai cột (ví dụ Height tầng 1 và Size tầng 2), sửa ô Size: chỉ ô Size đổi, báo "skipped 1". (5) Ống nước: cột Size gõ `DN80` cho nhiều tầng; nước ngưng: cột Units gõ `2` cho nhiều tầng. (6) Esc: không đổi. Sửa MỘT ô như cũ (cỡ gõ sai vẫn bị giữ và có cảnh báo "không hiểu cỡ"). (7) Apply như trước.
- Đã kiểm tự động: `MepRiserTests` (TableEdit).

### T147. Ống tròn chỉ còn cỡ bước 50 mm (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Dialog cỡ của `HVACDUCTLINE`: ô "Round ducts (50 mm steps: 100, 150, 200 ...) instead of rectangular", dòng bước cỡ ghi "(rectangular; round ducts always 50 mm)". (2) Calculate, tích Round: mọi cỡ Auto là D100, D150, D200 ... D1250 (không còn D125, D160, D315, D630), dù bước cỡ chữ nhật là 50 hay 100. (3) Calculate với "Round ducts for the whole branch ..." và ống mềm: 600 CMH cấp cho D300 ở cả cột Size và Flex D (trước là D315). (4) Gõ tay `D315` vẫn được nhận, không cảnh báo. (5) Bản vẽ mẫu thiếu block `Round D<n>` / `VCD D<n>` của cỡ mới (ví dụ D350, D450): block được tạo từ cỡ gần nhất, Apply không lỗi, dòng lệnh báo "Created ...". (6) `HVACQTO`: dòng `Ø<n> mm` đúng cỡ mới.
- Đã kiểm tự động: `DuctSizingTests` (dãy cỡ), `DuctLineFlexTests`, kịch bản `ductline_round_last` (AutoCAD; D300).

## Phần 31. `HVACDUCTLINE`: cả nhánh tròn, nhãn cùng layer ống; ống mềm đầu phẳng đúng hai đầu đường (16/12)

### T148. `HVACDUCTLINE`: nhánh có co, ống tròn từ chỗ rời trục (AutoCAD 2023 và ZWCAD 2026, `docs/DUCTLINE_ROUND_PLAN.md` mục 5)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: một trục có nhánh gấp khúc (2 co) tới miệng gió và đầu trục đi tiếp, có thể rẽ góc sau nhánh cuối; chế độ Calculate, tích "Flexible duct to diffusers", "Round ducts for the whole branch before the flexible duct", "Volume damper (VCD) at every branch".
- Các bước và mong đợi: (1) Chữ của ô tích không bị cắt trong dialog. (2) Bảng cỡ: mọi đoạn của nhánh và của đầu trục sau nhánh cuối là `D<n>`, trục vẫn chữ nhật. (3) Gõ `300x200` vào một dòng của nhánh: chỉ đoạn đó thành chữ nhật, có côn chuyển. Xoá ô: về D. (4) Yes: chân rẽ 45°, van `VCD D<n>`, ống tròn, co tròn, ống tròn, ống mềm; không còn đoạn chữ nhật nào trong nhánh. (5) Nhánh có đoạn quá ngắn cho co tròn: dòng lệnh báo "The branch to the flexible duct at ... does not fit with D... from its start ..." hoặc "... is too short for D...: it stays ...", nhánh vẫn được vẽ. (6) Nhánh có miệng gió nằm trên đường (inline): chỉ phần sau miệng gió đó tròn. (7) `U` một lần: mất hết.
- Đã kiểm tự động: `DuctLineFlexTests` (RoundBranch...), kịch bản `ductline_round_branch` (AutoCAD, kèm `HVACQTO`).

### T149. `HVACDUCTLINE`: chữ cỡ ống / lưu lượng cùng layer với ống (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Tích nhãn trong chế độ Calculate (cỡ và lưu lượng, rồi chỉ cỡ) và trong chế độ tags / fixed: chữ nằm trên layer của ống (ví dụ `EIA_1 SUPPLY AIR`), màu ByLayer; tắt layer đó thì cả ống và chữ ẩn. (2) Bản vẽ mới không có thêm layer `EIA_1 Airflow+velocity`. (3) Chạy lại `HVACDUCTLINE`, `HVACDUCTCHECK`, `HVACQTO` trên vùng có nhãn: kết quả như khi không có nhãn. (4) `HVACMEPRISER`: nhãn vẫn ở layer cũ.
- Đã kiểm tự động: các kịch bản `ductline_sized`, `ductline_offset`, `ductline_continue`, `bridge_ductline_labels` (AutoCAD).

### T150. Ống mềm đầu phẳng: hai cạnh đúng hai đầu đường (AutoCAD 2023 và ZWCAD 2026, `docs/DUCTLINE_VCD_PLAN.md` mục 5)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) `HVACFLEXDUCT`, `Flat`, bấm hai điểm, rồi nhiều điểm có co: bắt trung điểm của cạnh phẳng ở mỗi đầu đúng điểm đã bấm, không thò ra ngoài; hình xem trước giống hình vẽ ra. (2) Chế độ `Line` trên line, pline có cung: hai cạnh đúng hai đầu đường, vuông góc với đường. (3) `HVACDUCTLINE` với ô "Flat ends ...": cạnh đầu trùng mép ống cứng (hoặc van, chân rẽ), cạnh cuối đúng đầu đường nét đơn. (4) `Round`: hình như trước. (5) `HVACQTO`: chiều dài bằng chiều dài đường. (6) Ống mềm phẳng vẽ trước 16/12: `HVACQTO` vẫn đếm, dài hơn trước khoảng D/2.
- Đã kiểm tự động: `UnitCoreTests` (FlexFlatCase), `DuctLineFlexTests` (FlatEndAsDrawn), kịch bản `flexduct_flat_end`, `ductline_vcd`, `ductline_round_branch` (AutoCAD).

## Phần 32. `HVACSUMTEXT`: cộng số trong các chữ đã chọn (16/12)

### T151. `HVACSUMTEXT`: cộng và ghi tổng (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Điều kiện: bản vẽ có vài chữ lưu lượng (`600 CMH`, nhãn ống `500x400` / `3600 CMH` hai dòng của `HVACDUCTLINE`), vài chữ khác (`FCU-01`, `500x400`).
- Các bước và mong đợi: (1) Gõ `HVACSUMTEXT`, quét cửa sổ qua cả ống và chữ: chỉ chữ được chọn; dòng lệnh báo "Total: ... CMH (n texts)" đúng như cộng tay, rồi "Skipped ..." liệt kê chữ bị bỏ. (2) Bấm một điểm (bắt osnap): chữ tổng nằm đúng điểm, cùng layer, kiểu chữ, cao, màu, góc xoay với chữ được cộng đầu tiên. Chọn bằng cửa sổ thì CAD tự xếp thứ tự; muốn lấy dáng của chữ nào thì bấm chữ đó trước. (3) `U` một lần: mất chữ tổng. (4) Chạy lại, Enter hoặc Esc ở chỗ hỏi điểm: không ghi gì. (5) Chọn chữ trước rồi mới gõ lệnh: không hỏi chọn lại. (6) Trong layout và trong khung nhìn đang mở: chữ nằm đúng không gian đang dùng.
- Đã kiểm tự động: `SumTextTests` và các kịch bản `sumtext`, `sumtext_none`.

### T152. `HVACSUMTEXT`: nhiều đơn vị và chữ của bản vẽ thật (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)  [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Chọn lẫn `4.5 kW`, `600 CMH`, `250 L/s`, `12.5`: mỗi đơn vị một tổng riêng, không quy đổi; tổng ghi ra là một MTEXT mỗi đơn vị một dòng. (2) `m3/h`, `m³/h`, `CMH` là một nhóm. (3) `1,200` là 1200; `1.200` và `1,2` là 1.2. (4) Chữ có hai số kèm đơn vị, `2x600 CMH`, `1 200 CMH`: bị bỏ qua và báo "(more than one number)". (5) Chữ của văn phòng khác (MTEXT có định dạng, gạch chân, font TCVN3): số đọc đúng. (6) Khoá layer của chữ: lệnh báo layer bị khoá, không hỏi điểm, không ghi gì.
- Đã kiểm tự động: `SumTextTests` và các kịch bản `sumtext_units` (UCS xoay), `sumtext_none`.

## Phần 33. `HVACSHEETRENAME`: đổi tên hàng loạt sheet của sheet set (25/12, chỉ AutoCAD)

ZWCAD 2026 không hỗ trợ (máy chủ sheet set `ZwDST.dll` không cho add-in tạo Sheet Set Manager; `docs/SHEET_RENAME_PLAN.md` mục 2): trên ZWCAD lệnh chỉ báo "not supported". Làm trên BẢN SAO của một sheet set thật (copy cả thư mục `.dst` và các DWG).

### T153. `HVACSHEETRENAME`: tên sheet, số sheet, bảng Sheet Set Manager cập nhật (AutoCAD 2023)
- [ ] Đạt (AutoCAD)
- Ghi chú:

- Điều kiện: mở sheet set (bản sao) trong Sheet Set Manager (`SHEETSET`), có ít nhất một subset.
- Các bước và mong đợi: (1) Gõ `HVACSHEETRENAME`: hộp thoại liệt kê sheet đúng thứ tự như bảng SSM, subset là dòng xám (không chọn được), cột Number / Sheet Title / Layout name / DWG file. Mở hai sheet set: chọn được trong ô "Sheet set". (2) Chọn dòng bằng bấm, Shift, Ctrl, Ctrl+A: cột New value và Status đổi ngay khi gõ. (3) Sheet Title, mẫu `{number} - {title}` rồi `Tầng {n}` (Digits 2, Start 1): giá trị mới đúng thứ tự các dòng đã chọn; mẫu `{abc}` báo "unknown placeholder" màu đỏ. (4) Apply: hộp báo "Changed n, skipped m", đường dẫn file `.dst.<ngày-giờ>.bak` có thật bên cạnh `.dst`; bảng SSM hiện tên mới NGAY (nếu chưa, đóng mở lại sheet set rồi ghi chú lại: đây là điều chưa kiểm được tự động). (5) Number, Find `M-` Replace `ME-`: chỉ số có `M-` đổi; trùng số với sheet khác thì dòng vàng "Warning" nhưng vẫn đổi. (6) Trường (field) SheetTitle / SheetNumber trong khung tên của DWG đang mở: cập nhật sau `REGEN` / `UPDATEFIELD`. (7) Không còn sheet set nào mở: lệnh hỏi file `.dst` (hộp chọn file), chạy xong thì sheet set đó đóng lại.
- Đã kiểm tự động: `SheetRenameTests` (lõi) và `tests\SheetRenameAcad\run-tests.ps1` (accoreconsole: `title_pattern`, `number_selected_open`, `number_duplicate_warning`).

### T154. `HVACSHEETRENAME`: tên layout trong DWG đang mở và DWG đóng (AutoCAD 2023)
- [ ] Đạt (AutoCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Mở MỘT DWG của sheet set, các DWG khác đóng. Layout name, Find `Layout` Replace `M`: dòng của layout trùng tên trong cùng DWG (kể cả layout không thuộc sheet set) đỏ "already has (or gets) a layout"; tên có `|`, `:`, khoảng trắng đầu / cuối, `Model` đỏ. (2) Apply: tab layout của DWG đang mở đổi tên ngay, bản vẽ CHƯA lưu (hộp báo nhắc lưu); DWG đóng được lưu lại (mở ra thấy tên mới, phiên bản file không đổi). (3) Trong SSM bấm đúp từng sheet đã đổi: mở đúng layout (liên kết không gãy). (4) `U` sau lệnh: tên layout trong bản vẽ đang mở KHÔNG quay lại (lệnh không ghi undo cho việc đổi tên, để khớp với `.dst`). (5) Hai layout cùng DWG đổi chéo tên (mẫu `{layout}` với Title tạm đặt thành tên của nhau, hoặc thứ tự Start / Step): đổi được qua tên tạm. (6) Mở hai DWG của sheet set cùng lúc, đổi layout của DWG không phải bản vẽ hiện hành: tab của nó cũng đổi.
- Đã kiểm tự động: `tests\SheetRenameAcad\run-tests.ps1` (`layout_open_and_closed` gồm `UNDO 2`, `layout_swap`, `layout_duplicate`).

### T155. `HVACSHEETRENAME`: DWG chỉ đọc, đang bị người khác mở, thiếu file, sheet set đang khoá (AutoCAD 2023)
- [ ] Đạt (AutoCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Đặt một DWG thuộc tính Read-only: dòng của nó đỏ "read-only", các dòng khác vẫn đổi. (2) Mở một DWG bằng AutoCAD thứ hai (hoặc người khác trên mạng): dòng đỏ "open in another program or by another user" hoặc, nếu vừa bị mở sau khi hộp thoại hiện, báo bị bỏ qua trong hộp kết quả. (3) Đổi tên / xoá một DWG: dòng đỏ "the DWG file is missing". (4) Sheet set đang được sửa trong SSM ở máy khác (bị khoá): Apply báo "nothing was changed: the sheet set is locked ..." và không đổi gì. (5) Sau mọi trường hợp: các sheet báo bỏ qua giữ tên cũ trong SSM và trong DWG.
- Đã kiểm tự động: `layout_open_and_closed` (C.dwg chỉ đọc), `layout_locked` (B.dwg bị giữ không chia sẻ).

## Phần 34. `HVACCOPYTOLAYOUTS`: chép đối tượng paper space của một layout sang các layout khác (25/12)

Làm trên BẢN SAO một bản vẽ có nhiều layout (khung tên, ghi chú, viewport chữ nhật và viewport cắt theo đường bao). Lệnh XOÁ HẾT đối tượng (trừ viewport) trên các layout đích trước khi chép: chỉ thử trên bản sao. `docs/COPY_LAYOUTS_PLAN.md`.

### T156. `HVACCOPYTOLAYOUTS`: hộp thoại, xác nhận, kết quả trên các layout đích (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)
- [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Đứng ở một layout có khung tên, gõ `HVACCOPYTOLAYOUTS`: hộp thoại liệt kê các layout paper space đúng thứ tự tab (không có Model); nguồn mặc định là layout hiện hành, mọi layout khác được tick; mỗi dòng đích có số "Will erase", "Will copy", "Kept" (viewport, đường bao cắt). Đổi nguồn: dòng nguồn xám, không tick được; "Tick all" / "Tick none" đúng. (2) OK: hộp hỏi Yes/No liệt kê từng layout; No thì quay lại hộp thoại, không đổi gì; Cancel thì dòng lệnh báo "cancelled: nothing was changed". (3) Yes: trên mỗi layout đích mọi đối tượng cũ biến mất trừ viewport (cả viewport chính của layout), bản sao nằm đúng toạ độ của layout nguồn, đúng layer (viewport của đích được dời theo mốc, xem T160), block có thuộc tính giữ giá trị của nguồn; viewport của nguồn KHÔNG bị chép; đối tượng nguồn nằm dưới (draw order) vẫn nằm dưới trong các bản sao. (4) Dòng lệnh: "erased n, copied m" từng layout, số viewport giữ lại, dòng "skipped" (viewport, đường bao cắt). (5) Chạy lại lần hai: không bị nhân đôi. (6) `U` một lần: cả việc xoá lẫn chép trên mọi layout quay lại. (7) Layout nguồn không thay đổi gì.
- Đã kiểm tự động: `CopyLayoutsTests` (lõi) và các kịch bản `copylayouts`, `copylayouts_twice`, `copylayouts_undo` (AutoCAD 2023 accoreconsole 25/12; ZWCAD 2026 26/12).

### T157. `HVACCOPYTOLAYOUTS`: layer khoá / đóng băng / tắt, viewport cắt, field, group (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)
- [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Trên layout đích có đối tượng trên layer KHOÁ, layer đóng băng, layer tắt: sau lệnh chúng bị xoá, các layer vẫn khoá / đóng băng / tắt như trước; dòng lệnh ghi "(n on locked layers, which stay locked)". (2) Đối tượng nguồn trên layer khoá cũng được chép. (3) Layout đích có viewport cắt theo đường bao (VPCLIP bằng polyline hoặc circle): viewport và đường bao còn nguyên hình dạng (có thể được dời cùng nhau, xem T160), viewport vẫn cắt đúng. Layout nguồn có viewport cắt: đường bao KHÔNG xuất hiện trên đích. (4) Khung tên có field (tên layout `CTAB`, SheetNumber): sau khi chuyển sang layout đích và `REGEN` (hoặc `UPDATEFIELD`) field hiện đúng giá trị của layout đích; ghi chú lại nếu ZWCAD khác. (5) Đối tượng trong một group: bản sao không thuộc group nào (chọn bản sao chỉ chọn từng cái), group gốc vẫn chỉ gồm đối tượng nguồn; chạy `AUDIT` không báo lỗi.
- Đã kiểm tự động: kịch bản `copylayouts` (layer khoá / đóng băng / tắt, viewport cắt, field còn giá trị cũ "P1" trước khi regen, group), `copylayouts_env` (nguồn không phải layout hiện hành).

### T158. `HVACCOPYTOLAYOUTS`: chỉ chép đối tượng đã chọn (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)
- [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Ở layout nguồn chọn trước vài đối tượng (có cả một viewport), rồi gõ lệnh: ô "Only the selected objects (n objects selected on ...)" bật sẵn, số "Will copy" bằng số đã chọn trừ viewport. (2) OK, Yes: chỉ các đối tượng đã chọn được chép, nhưng layout đích vẫn bị xoá hết đối tượng cũ (trừ viewport). (3) Đổi nguồn sang layout khác trong hộp thoại: ô đó tắt và mờ đi (vùng chọn chỉ tính trên layout hiện hành). (4) Không chọn gì trước: ô đó mờ, mọi đối tượng của nguồn được chép. (5) Chọn trong một viewport đang mở (model space): ô đó mờ.
- Đã kiểm tự động: kịch bản `copylayouts_selected` (chọn TEXT, INSERT và VIEWPORT, chỉ hai đối tượng được chép).

### T159. `HVACCOPYTOLAYOUTS`: không có gì để chép thì không xoá gì; hộp kết quả (AutoCAD 2023 và ZWCAD 2026; không phải nguyên nhân lỗi người dùng báo 26/12, xem T160)
- [ ] Đạt (AutoCAD)
- [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Trên bản sao, đứng ở một layout TRỐNG (hoặc chỉ có viewport) rồi gõ `HVACCOPYTOLAYOUTS`: nguồn mặc định là layout đó, cột "Will copy" là 0, dòng dưới nút OK báo đỏ "Nothing to copy: layout ... (viewports are never copied), so no layout was changed..." và nút OK mờ. (2) Đổi nguồn sang layout có khung tên: dòng đó trở lại bình thường, OK bật. (3) OK, Yes: chép xong hiện hộp "HVACCOPYTOLAYOUTS from ... erased n, copied m" (mỗi layout một dòng); dòng lệnh cũng kết thúc bằng dòng tổng đó. (4) Chuyển sang từng layout đích: bản sao hiện ngay (không cần `REGEN`), các đối tượng cũ đã mất, viewport còn. (5) Nếu lệnh báo "stopped, nothing was changed: ..." (hộp cảnh báo) thì KHÔNG layout nào bị xoá; ghi lại nguyên văn thông báo đó.
- Đã kiểm tự động: `CopyLayoutsTests` (lõi), kịch bản `copylayouts_nothing`, `copylayouts_nothing_dialog`, `copylayouts_failed` trên cả hai CAD (26/12); trên ZWCAD đường thật (hộp thoại bấm bằng UI Automation, không test mode) chép đúng và hiện bản sao trên layout đích (ảnh chụp), cả trên bản sao một bản vẽ thật (`CAD/C1-DHTG...`, 110 đối tượng sang Layout2).

### T160. `HVACCOPYTOLAYOUTS`: khung tên ở mỗi layout nằm một chỗ khác nhau, dời viewport theo mốc (AutoCAD 2023 và ZWCAD 2026, lỗi người dùng báo 26/12)
- [ ] Đạt (AutoCAD)
- [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Trên bản sao bản vẽ đã bị lỗi, layout nguồn có góc trái dưới khung tên ở (0,0,0): gõ lệnh, cột "Mark and move of the viewports" ghi mốc và độ dời của từng layout đích, ví dụ "Frame block A1-KT, move viewports -1200, 0". (2) Đổi "Align by" sang Frame block / Plot window / Keep coordinates: cột này đổi theo. Ô vàng khi không tìm được mốc hoặc khi khung tên và cửa sổ in lệch nhau quá 1 mm. (3) OK, Yes, rồi mở từng layout đích, kể cả các layout ở xa (nếu màn hình trống thì `ZOOM` `E`): khung tên ở (0,0,0), viewport nằm đúng chỗ trong khung, hình trong viewport, tỉ lệ, khoá hiển thị và layer đóng băng riêng của viewport không đổi. (4) Viewport cắt theo polyline / circle: đường bao và viewport dời cùng nhau, đúng một lần. (5) `U` một lần: mọi thứ trở lại như cũ. (6) Layout ĐÃ chạy bằng bản cũ: ô vàng "no move, but the plot window gives ..."; chỉ tick các layout đó, chọn "Plot window" rồi chạy. Phải chọn đúng ngay lần đầu: nếu đã chạy Auto có chép page setup thì cửa sổ in cũ mất, hãy `U` rồi chạy lại.
- Đã kiểm tự động: `CopyLayoutsTests` (lõi) và tám kịch bản `copylayouts_far*` trên AutoCAD 2023 và ZWCAD 2026 (26/12).

### T161. `HVACCOPYTOLAYOUTS`: chép page setup của layout nguồn (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)
- [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Để ô "Copy the page setup of the source layout" bật (mặc định), chạy lệnh rồi mở `PAGESETUP` ở vài layout đích: máy in, khổ giấy, vùng in và cửa sổ, offset, tỉ lệ, hướng giấy, bảng nét in giống layout nguồn; tên layout và thứ tự tab không đổi. (2) `PREVIEW` ở layout đích: khung tên nằm trọn trên giấy như layout nguồn. (3) Bỏ tick ô đó: page setup của các layout đích giữ nguyên. (4) Nguồn dùng máy in không có trên máy này: page setup vẫn được chép theo tên. (5) Nếu lệnh báo "the page setup of ... could not be copied" thì KHÔNG layout nào bị đổi; ghi lại nguyên văn, rồi bỏ tick ô đó và chạy lại.
- Đã kiểm tự động: kịch bản `copylayouts_far`, `copylayouts_far_keep`, `copylayouts_far_undo`, `copylayouts_far_failed` trên AutoCAD 2023 và ZWCAD 2026 (26/12). `PREVIEW` chưa kiểm. Trên ZWCAD, U không trả lại riêng ô in độ trong suốt (plot transparency) của layout đích.

### T162. `HVACCOPYTOLAYOUTS`: khung tên là xref (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)
- [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Trên bản sao bản vẽ có khung tên là xref (chép cả file khung tên), layout nguồn có khung ở (0,0,0), các layout khác có cùng xref ở chỗ khác: gõ lệnh, cột mốc ghi "Frame block <tên xref>, move viewports ...". (2) OK, Yes, rồi mở từng layout đích: khung tên hiện đúng ở (0,0,0), viewport nằm đúng trong khung; `XREF` vẫn liệt kê khung tên một lần, trạng thái Loaded, không bị bind. (3) Lưu, đóng, mở lại: khung tên vẫn hiện. (4) Layout dùng cùng file khung nhưng tên xref khác (ví dụ KHUNG-1): lệnh lấy cửa sổ in làm mốc; nếu không in theo Window thì ô vàng "No mark". (5) `Unload` xref khung tên rồi gõ lệnh: không được lấy làm mốc (cửa sổ in, hoặc ô vàng "No mark"); nên `Reload` trước khi chạy. (6) Xref báo "Not Found": vẫn được lấy làm mốc theo điểm chèn, không có ô vàng; xem độ dời có đúng ý không.
- Đã kiểm tự động: bốn kịch bản `copylayouts_xref*` trên AutoCAD 2023 và ZWCAD 2026 (26/12); chưa kiểm hình hiển thị và lưu / mở lại.

### T163. `HVACREFRIG`: một dàn nóng ở gốc (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)
- [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Đặt block `ODU-10 HP`, vẽ nháp ống từ dàn nóng tới vài dàn lạnh, gõ `HVACREFRIG`, pick gốc ở đầu ống nằm trên dàn nóng. Bảng cỡ có thêm dòng "Root" với nguồn "Outdoor unit ODU-10 HP" và 10 HP; tiêu đề bảng là "Indoor and outdoor units"; ống chính (Main) là 22.2/9.5 theo 10 HP. (2) Đổi HP ở dòng Root: ống chính đổi theo. Đổi HP ở ô "Outdoor unit" phía trên: HP này thắng cho ống chính và tỉ lệ kết nối. (3) Chọn cả dàn nóng lẫn dàn lạnh rồi dùng ô gán hàng loạt: chọn một HP thì chỉ dòng dàn nóng đổi, chọn một chỉ số thì chỉ dòng dàn lạnh đổi. (4) Apply: refnet, layer, nhãn như trước; chạy lại lần hai không đổi gì.
- Đã kiểm tự động: kịch bản `refrig_odu_root` trên AutoCAD 2023 (29/12); danh sách HP theo dòng và gán hàng loạt đã thử trên hộp thoại dựng ngoài CAD. Chưa chạy trên ZWCAD, chưa kiểm hình xem trước.

### T164. `HVACREFRIG`: dàn nóng ghép 2-3 module (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)
- [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Dùng `HVACPLACEODU` đặt một dàn nóng trên 24 HP (2-3 module), vẽ nháp ống nối các module rồi tới dàn lạnh, pick gốc ở một module. Mỗi ống module theo HP của module đó, ống giữa hai chỗ nối theo tổng HP, ống tới refnet đầu theo tổng cả hệ. (2) Chỗ nối các module KHÔNG có block refnet và không có cảnh báo R1-R3; dòng kit và dòng lệnh ghi "outdoor kit BHFQ22P1007 (2 modules, ...)" hoặc "BHFQ22P1517 (3 modules, ...)". (3) Pick gốc ở đầu trục thay vì ở module (chỉ vẽ phần dàn nóng): cỡ ống giống hệt. (4) Tổng trên 42 HP: có ghi chú cỡ ống chưa được xác nhận.
- Đã kiểm tự động: kịch bản `refrig_odu_modules` trên AutoCAD 2023 (29/12), test lõi cho cả hai chiều. Chưa chạy trên ZWCAD.

### T165. `HVACREFRIG`: mặt bằng mái nhiều tuyến dàn nóng (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)
- [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Trên bản sao mặt bằng mái có vài tuyến riêng, mỗi tuyến từ dàn nóng về một đầu tự do ở trục: chọn tất cả, pick gốc ở một tuyến. Mọi tuyến được tính trong cùng một lần, mỗi tuyến theo HP của nó; dòng lệnh liệt kê "Separate line n: ... HP". (2) Bấm từng dòng S trong bảng: ống tương ứng sáng lên đúng tuyến. (3) Tuyến không có dàn nóng, hoặc có hai đầu tự do, vẫn được báo là không nối với gốc và giữ nguyên layer. (4) Một lần U trả lại tất cả.
- Đã kiểm tự động: kịch bản `refrig_odu_roof` trên AutoCAD 2023 (29/12). Chưa kiểm xem trước, U, và ZWCAD.

### T166. `HVACREFRIG`: sơ đồ sai và dàn nóng cục bộ (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)
- [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Vẽ dàn lạnh ở cả hai phía của một dàn nóng: có cảnh báo "both sides of the outdoor units", các ống đó không có cỡ và nút Apply bị khoá cho tới khi chọn cỡ bằng tay. (2) Pick gốc ở dàn lạnh trong khi dàn nóng nằm ở đầu khác: cảnh báo nhắc chọn dàn nóng làm gốc. (3) Đầu ống nằm trên `OU-NIV ...` / `OU-HP ...` / `OU-n BTUH`: có cảnh báo lấy cỡ ống theo dữ liệu của hãng.
- Đã kiểm tự động: (1) và (2) bằng test lõi; (3) đã chạy thử một lần trên AutoCAD 2023 (29/12), không thành kịch bản.

### T167. `HVACDRAIN`: dàn nóng và dàn lạnh 22.4 / 28 kW (AutoCAD 2023 và ZWCAD 2026)
- [ ] Đạt (AutoCAD)
- [ ] Đạt (ZWCAD)
- Ghi chú:

- Các bước và mong đợi: (1) Vẽ nháp ống nước ngưng có dàn nóng `ODU-8 HP`, `ODU-20 HP` và một dàn lạnh 28 kW, độ dốc 1/100. Bảng ghi "Outdoor unit ODU-20 HP, counted as 20 HP × 2.64 kW" (52.8 kW). Ống 8 HP là D34, 20 HP là D48, dàn lạnh 28 kW là D34, các ống về điểm xả không nhỏ hơn. (2) Dàn lạnh 16 kW trở xuống vẫn D27. (3) Sửa kW của dàn nóng trong bảng: cỡ đổi theo; chạy lại lệnh thì kW đọc lại từ block. (4) `HVACMEPRISER` ống nước ngưng: tầng chỉ có một dàn 22.4 / 28 kW cho D34. Lưu ý: 6 L/h mỗi HP cho dàn nóng là GIẢ ĐỊNH.
- Đã kiểm tự động: kịch bản `drain_odu` trên AutoCAD 2023 (29/12) và test lõi; chưa chạy trên ZWCAD.
