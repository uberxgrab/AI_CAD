# Hướng dẫn dùng cầu nối AI (Phase 2 MVP) qua Copilot

Tài liệu cho người dùng, viết ngày 29/11/2026 (Phase 2 bước 5, `docs/PHASE2_PLAN.md`). Cầu nối cho phép
GitHub Copilot (VS Code, agent mode) làm việc trên **bản vẽ đang mở** trong AutoCAD: chuẩn hoá ống của tư vấn
khác, vẽ ống gió từ nét đơn, xuất BOQ, và (bước 6, 30/11) tìm phòng → tính tải → đặt dàn lạnh → vẽ tuyến nháp. Mọi thay đổi đều hiện preview trong CAD và chỉ được ghi khi bạn bấm
**Yes trong CAD**. AI không bao giờ nhận file DWG; nó chỉ thấy số liệu tóm tắt.

Danh sách thử tay (đánh dấu từng bước) nằm ở `docs/MANUAL_TESTS.md`, phần 1.

## 1. Cài đặt (một lần)

1. **Python:** repo có sẵn `venv`. `pywin32` (client named pipe) phải có trong venv:
   `venv\Scripts\python.exe -c "import win32pipe"` không báo lỗi là được. Nếu thiếu:
   `venv\Scripts\python.exe -m pip install pywin32==312`.
2. **VS Code:** mở thư mục `C:\Users\Admin\AI_CAD`. File `.vscode/mcp.json` đã có server `hvac-cad`
   (chạy `venv\Scripts\python.exe mcp_server.py`). Sau mỗi lần cập nhật repo: `Ctrl+Shift+P` →
   **Developer: Reload Window**, rồi `Ctrl+Shift+P` → **MCP: List Servers** → `hvac-cad` phải ở trạng thái
   Running. Trong khung chat Copilot chọn chế độ **Agent**, bấm biểu tượng công cụ: phải thấy 22 tool, trong
   đó có `cad_sessions`, `cad_selection`, `propose_norm`, `propose_ductline`, `export_boq`, `cad_result`, và (bước 6,
   30/11) `propose_rooms`, `propose_loads`, `propose_units`, `propose_routes`, và (giai đoạn D2, 01/12) `propose_load_units`, và (giai đoạn E, 01/12) `propose_water_sizes`.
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

Có thể nói thêm (10/12): "ghi nhãn cỡ ống, không ghi lưu lượng" (`labels="size"`; `"size_flow"` = cỡ và lưu lượng, chỉ khi tính cỡ); nét mới
bắt đầu ở đầu một ống đã có thì ống mới tự dời về trùng tâm ống cũ, muốn tắt thì nói "không nối với ống cũ" (`continue_existing=false`).

**Tính cỡ ống gió từ lưu lượng (giai đoạn E, 01/12).** Nói "tính cỡ ống từ lưu lượng" thì Copilot gọi `propose_ductline` với
`size_mode="calculate"` (mặc định vẫn là tag `HVACNORM`; `"fixed"` = một cỡ cho mọi đường). Sau khi bạn bấm đầu quạt/AHU, **bảng
lưu lượng và cỡ ống của `HVACDUCTLINE` mở trong CAD cho bạn** (không phải Copilot quyết cỡ): kiểm tra lưu lượng từng miệng gió,
sửa cỡ bằng tay nếu cần, bấm **Apply** (hoặc Cancel: Copilot nhận `cancelled`, không có gì được vẽ), rồi xem preview và bấm Yes/No như
trên. Copilot chỉ được gửi vào bảng: loại hệ (`preset`: supply / return / emergency / process), lưu lượng điền cho miệng gió chưa
đọc được (`fill_cmh`) và lưu lượng từng miệng gió theo toạ độ (`terminals`). Bảng có thể mở lâu: Copilot nhận `pending` thì hỏi bạn rồi
gọi `cad_result`. Ống vẽ ra có tag `HVACAI_FLOW`; lệnh `HVACDUCTCHECK` (chỉ đọc) kiểm lại vận tốc và Pa/m của ống đã có.

### 3.4 Xuất BOQ (`export_boq`)

Quét chọn vùng cần bóc khối lượng, rồi:

> "Xuất BOQ vùng này, hệ số dự phòng 1,05."

CAD mở **hộp Save** (như `HVACQTO`): bạn chọn thư mục và tên file `.xml`. Copilot báo tên file và số dòng theo
nhóm (thiết bị, ống gió theo cỡ, thép, đồng, uPVC, ống khác). Bấm Cancel ở hộp Save thì Copilot nhận
`cancelled`, không có file nào được ghi. Bản vẽ không bị đổi.

### 3.4b Tính cỡ ống nước (`propose_water_sizes`, giai đoạn E, 01/12)

Quét chọn các đường nét đơn của **một mạng** nước (cấp hoặc hồi), rồi:

> "Tính cỡ ống nước lạnh cấp (CHWS) cho mạng đang chọn."

CAD hỏi đầu nhà máy (bấm vào đầu chiller / bơm / ống đứng; Copilot cũng có thể truyền toạ độ), rồi **bảng tải (kW) và cỡ ống DN của
`HVACWATERSIZE` mở trong CAD cho bạn**: sửa tải, sửa cỡ, bấm **Apply** (ống chuyển sang layer `EIA_1 CHWS DN<n>`, cắt đúng chỗ đổi
cỡ, một nhóm Undo) hoặc Cancel. Copilot nhận `applied` (kèm bảng cỡ từng đoạn, số đoạn theo DN) hoặc `cancelled`. Nó chỉ gửi vào bảng: loại ống
(`pipe_type`), tải từng đầu cuối theo toạ độ (`terminals`), `fill_kw`, ΔT, COP, hệ số đồng thời, DN nhỏ nhất. Bảng ống thép là bảng của
bạn (DN15-DN600).

### 3.5 Phòng → tải lạnh → dàn lạnh → tuyến nháp (bước 6, 30/11)

Trên **bản sao** một mặt bằng kiến trúc (ví dụ `CAD\P-KT_dieu chinh_2.11.dwg`). Mỗi bước là một nhóm Undo riêng và
cần **vùng chọn riêng** trong CAD; chọn trước rồi mới hỏi Copilot.

1. **Tìm phòng (`propose_rooms`).** Quét chọn (crossing) quanh một mặt bằng, rồi:
   > "Tìm phòng trong vùng đang chọn."

   Lần đầu Copilot nhận `needs_wall_layers`: danh sách layer của vùng chọn (đếm cả đối tượng trong block) và các
   layer gợi ý (giống dialog `HVACROOMS`: layer đã tick lần trước, hoặc theo tên tường / cột / kính / cửa). Bạn xác
   nhận: "Layer tường là A-Tuong, Cot, VACH KINH, aH-Wall, Net cat, A-Netthay." Copilot gọi lại với `wall_layers`;
   `arch_rooms.py` chạy trong MCP server (CAD không bị treo). Từ 30/11 (giai đoạn C2) **mặc định CAD mở cửa sổ duyệt**
   (cùng cửa sổ của lệnh `HVACROOMS`, xem `docs/MANUAL_TESTS.md` T43) thay cho Yes/No: các phòng và hộp kỹ thuật được ghi
   thành **bản nháp** trên layer `HVAC-ROOM-DRAFT` (xanh lá, hộp KT tím, không in), và Copilot nhận ngay `review_open` cùng
   `review_id`. Copilot nói với bạn rằng cửa sổ duyệt đã mở, **chưa** ghi phòng, nó đang chờ bạn, và **không** tự chạy bước
   tải. Bạn duyệt trong CAD: rê chuột lên một dòng thì phòng sáng, nhấp đôi để zoom, đổi tên, đổi phòng ↔ hộp KT, xoá, sửa đường
   bao bằng grip, rồi bấm **Commit** (đường bao lên `HVAC-ROOM`, nhãn lên `HVAC-ROOM-TEXT`; phòng cũ của lần chạy trước trong
   vùng đó được thay; một nhóm Undo) hoặc **Cancel** (xoá bản nháp, không ghi gì). Duyệt xong thì nói: "Tôi duyệt xong rồi."
   Copilot gọi `cad_result(review_id)` và báo một trong bốn trạng thái: `review_open` (bạn vẫn đang duyệt), `committed` (đã ghi,
   kèm số phòng; gõ `U` một lần là hoàn tác phần ghi và bản nháp hiện lại), `cancelled`, `abandoned` (bạn xoá nháp bằng `E` / `U`
   hoặc đóng bản vẽ mà không bấm Commit hay Cancel). Trong lúc bạn duyệt, Copilot vẫn đọc được bản vẽ (`cad_drawing_info`,
   `cad_tagged`), nhưng `propose_rooms` lần hai bị từ chối cho đến khi bạn Commit hoặc Cancel; đóng cửa sổ bằng [x] không kết
   thúc gì (nháp còn, `HVACREVIEW` mở lại). Muốn luồng cũ (preview rồi Yes/No) thì nói: "Tìm phòng, hỏi tôi Yes/No như cũ"
   (`review: false`). Phòng bị dính nhau: vẽ thêm nét trên layer `HVAC-ROOM-SPLIT` rồi làm lại.
2. **Tính tải (`propose_loads`).** Chọn các đường bao phòng (ví dụ quét chọn cả mặt bằng: Copilot chỉ lấy các
   đường bao `HVAC-ROOM`), rồi:
   > "Tính tải lạnh các phòng đang chọn, hệ số an toàn 1,1. Phòng R5 là phòng họp."

   Loại phòng lấy theo tên phòng; `type_overrides` sửa loại (theo mã phòng R5 hoặc handle), `w_per_m2` sửa W/m²
   của một loại **chỉ cho lần gọi này** (file `heat_load_table.json` không bị đổi). Không nói hệ số thì dùng hệ số
   nhớ của dialog `HVACLOAD`. **Các giá trị W/m² hiện là GIÁ TRỊ TẠM (placeholder)**: kết quả kW chỉ để tham khảo.
   CAD in bảng phòng / loại / m² / W/m² / kW trên dòng lệnh và preview "loại kW" ở giữa mỗi phòng; bấm **Yes**:
   mỗi phòng có dữ liệu `HVACAI_LOAD`, nhãn thêm dòng "x.x kW", file `<bản vẽ>_HVACLOAD.csv` cạnh bản vẽ.
3. **Đặt dàn lạnh (`propose_units`).** Vẫn chọn các phòng, rồi:
   > "Đặt dàn cassette cho các phòng đang chọn, tối đa 14 kW một dàn, cách tường 600."

   Mỗi phòng có tải: dàn nhỏ nhất đủ tải (sai số 3 %), quá `max_kw` thì chia đều nhiều dàn (tối đa `max_units`).
   Phòng chưa có tải được liệt kê trong `rooms_without_load`. Preview khung dàn (đỏ = không đủ chỗ), bấm **Yes**:
   block `FCU-CAS-n kW` của template trên `EIA_1 MECHANICAL EQUIPMENT`; dàn cũ của cùng phòng được thay.
   **Gộp bước 2 và 3: duyệt tải và dàn lạnh trong một cửa sổ (`propose_load_units`, giai đoạn D2, 01/12).** Chọn các đường bao
   phòng (`HVAC-ROOM`, sau khi `propose_rooms` đã **committed**), rồi:
   > "Tính tải và chọn dàn lạnh cho các phòng đang chọn, cho tôi duyệt trong CAD."

   Giống `propose_rooms`: add-in chạy `heat_load.py` (như `HVACLOAD`), ghi tải và dàn lạnh thành **bản nháp** (dàn là block thật
   `FCU-CAS-n kW`, tag `HVACAI_UNITDRAFT`) rồi mở cửa sổ `HVACLOADUNITS` ("HVAC: review loads and units": mỗi phòng một dòng, loại,
   W/m², kW, model, số dàn, cảnh báo). Copilot nhận ngay `review_open` cùng `review_id`, các dòng phòng và nhắc **W/m² là GIÁ TRỊ TẠM**;
   nó nói đã mở cửa sổ, **chưa** ghi tải hay dàn nào, đang chờ bạn, và **không** gọi `propose_routes`. Bạn đổi loại phòng, W/m²,
   model và số dàn, dời dàn (`MOVE`), bỏ qua phòng, đổi hệ số an toàn rồi bấm **Commit** (ghi như `HVACLOAD` + `HVACPLACEUNITS` cùng lúc;
   một nhóm Undo) hoặc **Cancel** (xoá dàn nháp, không ghi gì). Duyệt xong thì nói: "Tôi duyệt xong rồi." Copilot gọi
   `cad_result(review_id)` và báo `committed` (kèm số phòng, số dàn, tổng kW, tên file CSV), `cancelled`, `abandoned` (nháp bị xoá hoặc
   bản vẽ đóng) hay `review_open` (vẫn đang duyệt). Lần gọi thứ hai bị từ chối cho tới khi bạn Commit hoặc Cancel; tool này **không có đường
   Yes/No** (nói "hỏi Yes/No" thì Copilot dùng `propose_loads` rồi `propose_units` như trên, hai tool này không đổi). Tuỳ chọn: `safety_factor`
   (0,5-3), `max_kw`, `max_units`, `clearance`, `tolerance_pct` (không nói thì dùng giá trị nhớ của hai dialog; không lưu lại).
4. **Tuyến nháp (`propose_routes`).** Chọn các block dàn lạnh, rồi:
   > "Vẽ tuyến nháp gas và nước ngưng từ các dàn đang chọn về hộp kỹ thuật gần nhất."

   `target="shaft"`: tâm hộp kỹ thuật (`HVAC-ROOM` loại shaft) gần nhất. Hoặc "… về điểm tôi bấm" (`target="pick"`,
   mặc định): CAD hỏi `Pick the riser or outdoor-unit connection point or [Shaft]`, **bạn bấm điểm trong CAD** (hoặc
   gõ `Shaft`). Hoặc toạ độ `[x, y]` mm. Preview các cây ống theo màu layer, bấm **Yes**: polyline trên
   `HVAC-DRAFT-REFRIG` / `-DRAIN` / `-POWER`. **Vị trí cổng ống của cassette là GIẢ ĐỊNH** (block mẫu không có cổng):
   kiểm tra trên dàn thật. Sau đó chạy `HVACREFRIG` / `HVACDRAIN` / `HVACPOWERWIRE` trên tuyến nháp, gốc ở điểm
   Copilot báo (`next_steps`).

   **Bấm cổng ống từng model (`pick_ports`, 03/12).** Nói "… và cho tôi bấm cổng của các model chưa có cổng"
   (`pick_ports="missing"`; `"all"` = mọi model): trước khi hỏi điểm đích, CAD in `Ports of <tên block>:`, tô sáng MỘT dàn
   của model đó và hỏi cổng ga, hướng ống ra, cổng nước ngưng, hướng (như nút "Pick ports from a unit..." của
   `HVACROUTEDRAFT`); **Esc** bỏ qua model đó. Quy tắc bấm được lưu ngay vào thiết lập `HVACROUTEDRAFT`, kể cả khi sau đó
   bạn trả lời **No**. Kết quả có `ports`: mỗi model một dòng, `picked` (vừa bấm), `rule` (quy tắc có sẵn, kèm `pattern`)
   hay `insertion` (điểm chèn). Với `port_mode="insertion"` thì `pick_ports` bị bỏ qua.

Gõ `U` một lần sau mỗi bước là bỏ đúng bước đó (ví dụ sau bước 4: mất tuyến nháp, dàn lạnh vẫn còn).

### 3.5b Họ dàn lạnh theo phòng, hồ sơ máy, dời dàn, ống đứng (U5 và R4, 02/12)

**Họ dàn lạnh theo phòng** (chọn các phòng như bước 3.5 rồi nói):

> "Đặt dàn cho các phòng đã chọn; phòng ngủ R1 dùng máy giấu trần FCU-DUCT, cụm 2 miệng gió, ống mềm 1,5 m; còn lại cassette."

Copilot gọi `propose_units` hoặc `propose_load_units` với `family` (họ chung, mặc định cassette `FCU-CAS`) và `rooms` = id phòng + họ
(`FCU-CAS`, `FCU-WALL`, `FCU-DUCT`, `FCU-CES` (VRV áp trần), `IU-CAS`, `IU-WALL`, `IU-DUCT`, `IU-AP-TRAN`, `IU-TU-DUNG`, `IDU`), `variant` (số miệng gió cấp của cụm
mẫu) và `flex_mm` (ống mềm 300-3000 mm). Không nêu thì lấy hồ sơ của loại phòng. Bạn vẫn quyết định trong CAD: Yes/No (`propose_units`) hoặc cửa sổ
duyệt (`propose_load_units`, các cột Family / Var. / Flex đã điền sẵn).

**Hồ sơ máy** (không cần CAD): "xem hồ sơ máy giấu trần" (`get_unit_profiles`) và "phòng họp dùng cụm 2 miệng gió, ống mềm 2 m, cách tường 600 mm"
(`set_unit_profile`). Tool ghi file `unit_profiles.json` trong thư mục dự án (Copilot sẽ nói rõ); lần đặt kế tiếp dùng giá trị mới, dàn đã đặt không bị
làm lại. Giá trị ngoài giới hạn (ống mềm ngoài 300-3000 mm, họ lạ, loại phòng lạ) bị từ chối.

**Dời một dàn cùng cụm của nó**: chọn ĐÚNG dàn đó (hoặc chọn cả phòng rồi nói "dàn số 1 của phòng R1") và nói:

> "Dời dàn này sát tường phía đông, cách 500 mm." / "Dời dàn này tới điểm tôi bấm." / "Dời dàn tới 5000, 4000 và xoay 90 độ."

Copilot gọi `move_unit` (`target` = `pick` hoặc `[x, y]` hoặc `north` / `south` / `east` / `west` kèm `offset_mm`; `rotation` tùy chọn). Dàn và mọi chi tiết
của cụm (hộp gió, miệng gió, VCD, ống mềm) dời như một khối cứng, rồi các kiểm tra cũ (miệng gió ngoài phòng, ống mềm quá 3 m, đè nhau) chạy lại và chỉ báo
cảnh báo MỚI. CAD hiện preview, bạn bấm Yes/No (một nhóm Undo). Cụm không được co lại cho vừa phòng nữa: nếu cảnh báo, hãy đổi `flex_mm` / `variant`
qua `propose_load_units` hoặc dời tiếp.

**Ống đứng** (`HVACMEPRISER`; không cần chọn trước):

> "Vẽ ống đứng gió cấp + hồi cho 3 tầng: tầng 1 và 2 đọc lưu lượng từ bản vẽ, tầng 3 cao 4,2 m lưu lượng 600 CMH."

Copilot gọi `propose_risers` với loại (`duct` / `water` / `drain`), cặp hay đơn, cài đặt và tên / chiều cao / lưu lượng từng tầng (tầng XA nguồn nhất đứng
đầu). Trong CAD **bạn** bấm điểm chuẩn từng tầng, hộc kỹ thuật (đường bao, góc trong, hướng) và điểm đặt bảng thống kê; bảng cỡ mở ra cho bạn sửa, bấm Apply,
rồi trả lời Yes/No cuối. AI không chọn cỡ; kết quả `applied` / `cancelled` / `no` / `esc`.

### 3.5c Tải và dàn theo từng phòng, AI sửa trong cửa sổ duyệt (P1 của `docs/AI_EDIT_FLEX_PLAN.md`, 04/12)

**Theo từng phòng** (chọn các phòng rồi nói):

> "Phòng R1 tính 180 W/m2, dùng dàn 7,1 kW; phòng R2 200 W/m2, hai dàn 5,6 kW; phòng R3 là phòng họp, máy giấu trần cách tường 600 mm."

Copilot gọi `propose_load_units` với `rooms` = id phòng + `type`, `w_per_m2`, `model` (kW của một model trong họ của phòng), `units` (số dàn),
`offset_mm` (khoảng cách dàn tới tường, chỉ máy giấu trần / IDU). `propose_loads` nhận `rooms` = id phòng + `type`, `w_per_m2`; `propose_units` nhận
`model`, `units`, `offset_mm` (từ chối `type` / `w_per_m2` vì phòng đã có tải). Các giá trị chỉ dùng cho lần gọi đó, không ghi vào `heat_load_table.json`.
Dàn nhỏ hơn tải vẫn được đặt, kèm cảnh báo "dàn nhỏ hơn tải"; kW không có trong họ dàn bị từ chối kèm danh sách kW hợp lệ.

**Khi cửa sổ duyệt đang mở** (sau `propose_rooms` hoặc `propose_load_units`) bạn có thể nhờ Copilot sửa thay mình:

> "Đổi phòng R2 thành 300 W/m2, phòng R3 dùng 2 dàn 7,1 kW, bỏ qua R1." / "Đổi tên R2 thành Phòng ngủ 1, R1 không phải hộp kỹ thuật."

Copilot gọi `review_read(review_id)` để đọc các dòng rồi `review_edit(review_id, ops)`; cửa sổ hiện thay đổi ngay, mỗi lần gọi là một nhóm Undo.
Copilot KHÔNG bấm Commit / Cancel: bạn kiểm tra rồi tự bấm. Cửa sổ đã đóng (Commit, Cancel, nháp bị xoá) thì tool báo trạng thái và không sửa gì.

**Cửa sổ do chính bạn mở bằng lệnh gõ** (`HVACROOMS`, `HVACREVIEW`, `HVACLOADUNITS`) cũng nhờ Copilot sửa được, không cần nhờ AI mở: cứ để cửa sổ mở trong bản vẽ hiện hành rồi nói yêu cầu, ví dụ
"dịch tên các phòng tiếng Trung sang tiếng Việt" (cửa sổ phòng) hoặc "phòng dưới 15 m2 không đặt dàn, văn phòng 250 W/m2, phòng họp 200 W/m2" (cửa sổ tải và dàn lạnh). Copilot gọi `review_read` / `review_edit`
không có `review_id`, kèm `kind` (`rooms` hoặc `load_units`; cần khi cả hai cửa sổ cùng mở), và `cad_drawing_info` cho biết cửa sổ nào đang mở (`review_windows`). Commit / Cancel vẫn do bạn bấm.

### 3.6 Khi bạn trả lời chậm

Nếu bạn để preview hoặc hộp Save mở quá 240 s, tool trả `pending` để Copilot khỏi bị ngắt. Trả lời trong CAD
xong thì nói: "Tôi đã bấm Yes, đọc kết quả đi." Copilot gọi `cad_result(id)` và nhận kết quả cuối. Cửa sổ duyệt phòng
(mục 3.5, bước 1) và cửa sổ duyệt tải và dàn lạnh (`propose_load_units`) khác: tool trả ngay `review_open`, nên bạn duyệt bao lâu cũng được; Copilot chỉ đọc kết quả khi bạn nói đã xong.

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
| `review_open` | Cửa sổ duyệt phòng (hoặc duyệt tải và dàn lạnh) đang mở (bình thường) | Duyệt, Commit hoặc Cancel trong CAD, rồi bảo Copilot đọc `cad_result` |
| `failed` ... "A room review is still open" | `propose_rooms` lần hai khi nháp lần trước còn trên `HVAC-ROOM-DRAFT` | Commit hoặc Cancel cuộc duyệt cũ (`HVACREVIEW` mở lại cửa sổ), rồi làm lại |
| `failed` ... "A loads and units review is still open" | `propose_load_units` lần hai khi nháp lần trước còn (phòng có tag `HVACAI_LOADDRAFT`) | Commit hoặc Cancel cuộc duyệt cũ (`HVACLOADUNITS` mở lại cửa sổ), rồi làm lại |
| `abandoned` | Nháp bị xoá (`E`, `U`) hoặc bản vẽ đóng mà không Commit / Cancel | Không có phòng (hay tải / dàn) nào được ghi; `HVACREVIEW` mở lại nếu nháp còn, hoặc bảo Copilot tìm phòng lại |
| `document_changed` | Đã đổi sang bản vẽ khác giữa chừng | Quay lại bản vẽ cũ, hoặc chọn lại và gọi lại tool |
| `failed` ... "HVACAIRUN did not start within 5 s" | Gõ chen một lệnh đúng lúc cầu nối gửi lệnh | Không có gì bị ghi; bảo Copilot làm lại |
| `failed` khi ghi BOQ | File `.xml` đang mở trong Excel | Đóng file trong Excel, làm lại |
| `version` | Add-in và Python khác phiên bản giao thức | Khởi động lại AutoCAD, `NETLOAD` DLL mới |

## 6. Đã kiểm tự động gì (để bạn tập trung vào phần cần màn hình)

`tests\BridgeCoreTests\Acad\run-e2e-real.ps1 -Drawings <thư mục bản vẽ thầu>` chạy toàn bộ luồng trên **bản sao**
M-1-07~10 và M-4-12~14 trong `accoreconsole` của AutoCAD 2021, với Copilot được thay bằng chính client MCP stdio:
mọi tool ở mục 3, câu trả lời yes/no/cancel giả lập, `pending` → `cad_result`, `busy`, hai phiên, Undo, log. Kết
quả 29/11: 103/103 qua. Từ 30/11 (bước 6) nó chạy thêm chuỗi phòng → tải → dàn lạnh → tuyến nháp → `U` trên bản sao
mặt bằng tầng 9 của `P-KT` (mục 3.5; từ C2 bước phòng đi qua cửa sổ duyệt, Commit bằng đáp án thử). Cầu nối mở duyệt
phòng (`review_open` → `committed` / `cancelled` / `abandoned`) có test riêng ở `run-replay.ps1` (lần chạy 5) và các kịch bản
`bridge_rooms_review*` trên cả hai CAD; cầu nối duyệt tải và dàn lạnh (`propose_load_units`, D2) cũng vậy (lần chạy 6 và các kịch bản `bridge_loadunits*`). Những gì **chỉ thử tay được**: preview trên màn hình, hộp Save thật (kể cả hỏi ghi đè),
bấm điểm bằng chuột/osnap, câu Yes/No do người trả lời, đường Idle + `HVACAIRUN` trong AutoCAD thật, giao diện và
giới hạn thời gian của Copilot, ZWCAD. Xem `docs/MANUAL_TESTS.md`.

## 7. Dùng Claude Code hoặc OpenAI Codex thay cho Copilot (thư mục host, 03/12)

Cùng server `hvac-cad` và cùng cầu nối `HVACAIBRIDGE`; chỉ khác "máy khách" chat. Mọi quy tắc ở mục 2 giữ nguyên
(preview + Yes/No trong CAD, AI không tự quyết cỡ ống). Kế hoạch: `docs/AI_HOSTS_PLAN.md`.

**Thư mục host `C:\Users\Admin\HVAC_AI_HOST`** (nằm ngoài repo, máy PC cùng đường dẫn) chỉ chứa bản hướng dẫn ngắn bằng tiếng Việt
(`CLAUDE.md` cho Claude Code, `AGENTS.md` cho Codex, sinh tự động từ prompt `hvac_assistant` của `mcp_server.py`), cấu hình server và quyền
chỉ-đọc: AI không sửa file, không chạy lệnh shell, chỉ dùng tool `hvac-cad`. Làm việc trong thư mục này (không mở repo) thì mỗi lượt tốn ít hơn và AI
không đòi sửa mã. Tạo / cập nhật (chạy lại bao nhiêu lần cũng được, nên chạy lại sau khi đổi prompt hoặc dời repo):

```powershell
powershell -File C:\Users\Admin\AI_CAD\hosts\setup-ai-hosts.ps1 -Claude -Codex            # chỉ tạo thư mục host
powershell -File C:\Users\Admin\AI_CAD\hosts\setup-ai-hosts.ps1 -Codex -WriteCodexConfig   # thêm: ghi khối [mcp_servers.hvac-cad] vào %USERPROFILE%\.codex\config.toml
```

`-WriteCodexConfig` sao lưu `config.toml` thành `config.toml.bak-<ngày giờ>` rồi chỉ thêm / thay khối `hvac-cad` (`tool_timeout_sec = 600` để chờ bạn duyệt trong CAD); các mục khác giữ nguyên. Không có cờ này, script chỉ in khối đó ra. Không đụng `.vscode\mcp.json`
(Copilot) và `.mcp.json` của repo.

**Claude Code.** Cài: https://claude.com/claude-code (Windows: `winget` hoặc trình cài đặt trên trang đó), đăng nhập bằng `claude` rồi `/login` (tài khoản Claude / Anthropic).
Dùng: `cd C:\Users\Admin\HVAC_AI_HOST`, `claude`; lần đầu chấp nhận tin cậy thư mục và duyệt server `hvac-cad` (hoặc `claude mcp list` xem trạng thái). Gõ `/hvac` để bắt đầu luồng có hướng dẫn; các tool đọc (`cad_sessions`, `list_drawings`, ...) không hỏi lại, mọi tool thay đổi bản vẽ / file vẫn hỏi.

**OpenAI Codex.** Cài: `npm install -g @openai/codex` (hoặc app Codex / tiện ích VS Code), đăng nhập `codex login` bằng tài khoản ChatGPT. Dùng:
`cd C:\Users\Admin\HVAC_AI_HOST`, `codex -s read-only` (lần đầu chọn tin cậy thư mục để Codex đọc `.codex\config.toml`); `codex mcp list` phải thấy `hvac-cad` (đã `-WriteCodexConfig`).
Tài khoản ChatGPT **miễn phí** có dùng được Codex (CLI / VS Code) hay không, và hạn mức bao nhiêu, CHƯA rõ (tài liệu chính thức chưa xác nhận); nếu bị từ chối hoặc hết hạn mức, đó là giới hạn của gói, không phải lỗi cầu nối: thử gói trả phí hoặc dùng Claude Code.

Bắt đầu mỗi buổi như mục 1: mở BẢN SAO bản vẽ, `HVACAIBRIDGE` → `Start`, rồi hỏi AI "kiểm tra kết nối CAD" (`cad_sessions`).
Thử tay: T74 (Claude Code) và T75 (Codex) trong `docs/MANUAL_TESTS.md`.
