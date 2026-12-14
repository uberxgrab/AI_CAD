# Kế hoạch: tính cỡ ống gió / ống nước lạnh và màn hình duyệt phòng, tải, dàn lạnh

Lập ngày 30/11/2026 theo yêu cầu của người dùng (4 ý, mục 1). **Đã duyệt ngày 30/11/2026** với các đề xuất của bản nháp, trừ
các chỉnh sửa của người dùng ở Q2, Q3, Q6 và hai loại hệ gió thêm ở Q17 (mục 9 "Quyết định 30/11"; các mục 3.A, 3.B, 5 đã sửa theo). Tiến độ ở mục 10 (P0, C1, C2 và C3 xong 30/11; D1, D2, A1, A2, B1, B2 xong 01/12: **mọi giai đoạn A-D đã xong, chỉ còn E "để sau"**).
Theo quy ước của repo, thêm file `.cs` mới và thay đổi luồng lệnh là thay đổi lớn, nên mỗi mục dưới đây liệt kê rõ file mới
và file sửa. Mọi API CAD dùng ở đây phải chạy được trên AutoCAD 2023 **và** ZWCAD 2026 (mục 4). Phong cách theo
`docs/PHASE2_PLAN.md`.

## 1. Mục tiêu và hiện trạng

Bốn yêu cầu của người dùng:

1. Lệnh vẽ ống gió có tính cỡ không? Chưa thì nghiên cứu cách tính và thêm vào (**A**).
2. Lệnh vẽ ống nước lạnh (chiller) có tính cỡ không? Chưa thì thêm (**B**).
3. Nhận diện phòng còn sai nhiều: sau khi chương trình nhận ra phòng, hộp kỹ thuật, tường, phải **cho xem trước để người
   dùng duyệt và tự sửa đường bao** rồi mới ghi (**C**). Giao diện: trỏ vào tên phòng trong danh sách thì phòng đó **sáng
   lên** trong bản vẽ.
4. Sau khi tính tải và chọn dàn lạnh cũng phải cho xem trước và sửa được; danh sách dàn lạnh cũng sáng theo (**D**).

Hiện trạng đã kiểm trong code (30/11):

| Việc | Hiện nay |
|---|---|
| Cỡ ống gió | Không lệnh nào tính từ lưu lượng. `HVACDUCT`: người dùng chọn cỡ từng tuyến. `HVACDUCTLINE`: cỡ từ tag `HVACNORM` hoặc một cỡ trong dialog. |
| Cỡ ống nước lạnh | `HVACPIPESIZE`: người dùng chọn layer cỡ (`EIA_1 CHWS DN40`). Không có lệnh vẽ/tính ống CHW. |
| Cỡ ống gas / nước ngưng | `HVACREFRIG`, `HVACDRAIN` đã tính từ kW dàn lạnh, qua `SizingForm` dùng chung (Recalculate / Apply / Cancel, sửa tay từng đoạn). **Mẫu để tái dùng.** |
| `HVACROOMS` | Python tìm phòng, preview transient + `[Yes/No]`, không sửa được (`RoomsOperation.Confirm`). |
| `HVACLOAD`, `HVACPLACEUNITS` | Mỗi lệnh có dialog modal riêng (bảng loại phòng / W/m², chọn model), rồi preview + Yes/No. |
| Cầu nối AI | `propose_rooms/loads/units/routes/ductline` gọi cùng các lớp `*Operation`, mỗi tool một Yes/No trong `HVACAIRUN`. |

Dữ liệu thật tìm thấy trong template (đã chuyển một **bản sao** `MEP_DWT_3.dwg` sang DXF ở thư mục nháp, không đụng repo):

- Block thiết bị có **chữ nằm trong định nghĩa block** (không phải attribute): `FCU-2.2 kW` có `540M3/H`; `Water-FCU 2.2 KW`
  có `6.32 LPM` và `390 m3/h`; `AHU-01` có `15 kw`, `2590 cmh`; `Supply Hepa_610x610` có `1200CMH`; quạt có CMH ngay trong
  tên (`Fan 4500CMH`, `Centrifugal Fan - 10000CMH`). Miệng gió (`HVAC-Circle Air Diffuser`, `HVAC-Circle Air Grill`, `SAG`,
  `Smoke Air Grill-WxH`) **không có số liệu**. Chiller tên theo RT (`Water Cooled Chiller - 100 RT`).
- `6,32 LPM` cho FCU 2,2 kW ứng với ΔT = 4,98 K (0,0477 L/s mỗi kW): template tự dùng **ΔT 5 K** cho nước lạnh.
- Layer: `EIA_1 CHWS DN15 … DN600` và `EIA_1 CHWR DN15 … DN600` có đủ 19 cỡ; CWS/CWR/HWS/HWR cỡ DN không có trong template
  (đã có quy tắc: lệnh tạo layer, `PipeCatalog.IsCreatedByCommand`). Layer chú thích có sẵn: `EIA_1 PIPE ANNOTATIONS`,
  `EIA_1 DUCT ANNOTATIONS`, `EIA_1 Airflow+velocity`.

## 2. Nguyên tắc chung (áp cho cả A–D)

1. **Bản vẽ là nơi giữ trạng thái, bảng/palette chỉ là cửa sổ nhìn.** Bản nháp phòng và dàn lạnh là đối tượng thật
   trong DWG (layer nháp / tag xdata nháp). Đóng palette, chạy U, lưu rồi mở lại: không mất gì và mở lại được bằng một
   lệnh. Cách này cũng cho người dùng dùng mọi công cụ CAD có sẵn (grip, PEDIT, MOVE, ROTATE) để sửa.
2. **Mọi thao tác ghi từ palette chạy như lệnh**: nút bấm xếp việc vào hàng rồi gọi `SendStringToExecute("_.HVACREVIEWDO ")`
   (lệnh ẩn như `HVACAIRUN`, không có dấu xuống dòng, chỉ khi `CMDACTIVE` = 0). Nhờ vậy có đúng bối cảnh lệnh: undo theo
   lệnh, có thể hỏi bấm điểm, không phải tự quản `LockDocument` trong UI không modal, cơ chế đã chạy trên cả hai CAD (suite
   `bridge`, 301/301). Khi người dùng đang giữa một lệnh khác, nút bị xám.
3. **Đọc và vẽ tạm** (làm sáng, danh sách, zoom) chạy thẳng trong UI, dưới `doc.LockDocument()`, không ghi vào DWG. Làm sáng
   bằng **transient** (cùng cách `PipeTransients` đang dùng cho preview `HVACREFRIG`), không dùng `Entity.Highlight` (mất
   khi regen/đổi chọn, cần mở đối tượng).
4. **Toán tính cỡ viết bằng C# không phụ thuộc AutoCAD**, như `RefrigSizingCore`/`DrainSizingCore`, kiểm bằng project console
   (không cần CAD). Lý do không dùng Python cho phần này: mỗi lần người dùng sửa một ô trong bảng phải tính lại ngay
   (vài ms), chạy một `python.exe` mỗi lần là quá chậm, và mọi lệnh tính cỡ hiện có đã là C#. Python vẫn là nguồn gốc của
   `heat_load.py` (tải) và `arch_rooms.py` (phòng); C# chỉ tính lại công thức đơn giản khi sửa trong bảng và bản ghi cuối
   vẫn do Python chạy (mục 6, D).
5. **Cầu nối AI không hiện dialog.** Với bước duyệt, tool trả ngay `review_open` (mục 7), người dùng duyệt trong CAD.

## 3. Bốn tính năng

### 3.A Tính cỡ ống gió (`HVACDUCTLINE`, chế độ "tính từ lưu lượng")

**Chọn chỗ đặt.** Cỡ cần cả cây ống (lưu lượng cộng dồn từ miệng gió về quạt). Chỉ `HVACDUCTLINE` có cây này (quạt/AHU làm
gốc, `DuctLinePlanner` đã dựng cây, tách tee, nhận biết tuyến). `HVACDUCT` vẽ từng tuyến tương tác và không biết lưu
lượng phía sau, nên:

- **v1: chỉ `HVACDUCTLINE`.** Dialog thêm lựa chọn "Cỡ ống: [theo tag HVACNORM / một cỡ cố định / **tính từ lưu lượng**]".
- `HVACDUCT`: **không đổi** (đã duyệt, Q7). Một lệnh kiểm chỉ đọc (`HVACDUCTCHECK`: vận tốc và tổn áp của ống đã
  vẽ) để sau.

**Luồng người dùng thấy** (chế độ tính):

1. Chọn đường nét đơn của một hệ, bấm đầu quạt/AHU (như hiện nay).
2. Dialog thiết lập tính cỡ (mặc định ở dưới), rồi bảng `SizingForm`:

```
+- Cỡ ống gió (nét đơn) -----------------------------------------------+
| Gốc: AHU-04  15000 CMH     Tổng miệng gió: 14200 CMH (lệch -5%)      |
| Loại hệ: [Cấp gió v]  Phương pháp: [Equal friction 0.80 Pa/m v]       |
| Trần v: chính 7  nhánh 5  nhánh cuối 3 (m/s, sửa được)  Giữ chiều cao [x]|
| Miệng gió            Nguồn               Lưu lượng (CMH)             |
|  T1  (12400,3300)    block Supply Hepa   1200                        |
|  T2  (15200,3300)    nhập tay            [ 800 ]   (sửa được)        |
|  T3  ...             chưa có             [     ]   <- cần nhập       |
| Đoạn  Vai trò  Lưu lượng   Cỡ tự động  Cỡ dùng      v     Pa/m       |
|  S1   chính    14200       1400x400    1400x400    7.0   0.8         |
|  S2   nhánh     3600        500x400     500x400    5.0   0.8         |
|  S3   nhánh con  800        250x200  ✎  300x200     3.7   0.7 ⚠vượt   |
|  (⚠ tỷ lệ cạnh > 4 hoặc chạm chiều cao tối đa: chỉ cảnh báo)           |
| [Điền hàng loạt...] [Tính lại] [Áp dụng] [Huỷ]                        |
+----------------------------------------------------------------------+
```

3. Sau Áp dụng: preview xanh/cyan/đỏ, hỏi Yes/No như cũ (`DuctLineOperation.Confirm`), rồi ghi một nhóm Undo. Không có phần
   hình học mới: cỡ đã tính chỉ **thay `Edge.Size`** trong planner, nên ống, tê, co, chuyển cỡ đều do code `HVACDUCT`
   hiện có vẽ.

**Phương pháp (mặc định, đều sửa được; con số chưa xác nhận ghi rõ).**

- Equal friction có trần vận tốc (ASHRAE; mặc định Revit 0,83 Pa/m): **0,8 Pa/m cấp và gió tươi, 0,65 Pa/m hồi và hút**.
  Trần vận tốc theo vai trò và **theo loại hệ (preset, mục dưới)**; preset cấp/hồi/gió tươi/hút: **chính 7 m/s, nhánh 5,
  nhánh cuối nối miệng gió 3** (khoảng khuyến nghị EngineeringToolbox
  4–7, 3–5, 1–3; trần âm học ASHRAE trên trần giả NC35 ≈ 8,9 m/s). Không tìm thấy nguồn Việt Nam có vận tốc (TCVN 5687:2024
  mục 6.11 không nêu; trỏ sang TCVN 13580/13581:2023, **chưa tìm được bản**): đây là giá trị tạm chờ người dùng.
- **Preset theo loại hệ** (quyết định 30/11, Q17): mỗi mạng chọn một preset trong dialog thiết lập tính cỡ của `HVACDUCTLINE`;
  preset đặt sẵn trần vận tốc của từng vai trò và phương pháp (R Pa/m), tất cả sửa được trước khi tính:

  | Preset | Chính | Nhánh | Nhánh cuối | R (Pa/m) | Ghi chú |
  |---|---|---|---|---|---|
  | Cấp gió / gió tươi (SA, OA, MA) | 7 | 5 | 3 | 0,8 | như trên |
  | Hồi / hút / thải (RA, EA, TA, KE) | 7 | 5 | 3 | 0,65 | như trên |
  | **Thông gió sự cố** | **20** | **15** | 15 | 0,8 (giữ làm tham chiếu; trần v là ràng buộc chính) | người dùng, 30/11 |
  | **Hút khí thải dây chuyền sản xuất** | **10** (mọi vai trò) | 10 | 10 | 0,8 | người dùng, 30/11 |

  Với hai preset mới người dùng chỉ cho trần vận tốc: nhánh cuối của "sự cố" đặt bằng nhánh (15, vì người dùng chỉ nêu chính và
  nhánh), R giữ 0,8 Pa/m; **ở vận tốc cao như vậy Δp/m lớn hơn nhiều so với 0,8 Pa/m**, nên với hai preset này phương pháp mặc
  định là "chỉ trần vận tốc" (chọn cỡ nhỏ nhất đạt v ≤ v_max, không áp R) và bảng vẫn hiện Pa/m để kỹ sư kiểm. Cả hai là
  **giả định cần xác nhận** (mục Q17).
  **Ánh xạ mã hệ → preset (người dùng xác nhận 01/12, Q20):** `SA`, `OA`, `MA` → cấp/gió tươi; `RA`, `EA`, `TA`, `KE` → hồi/hút/thải;
  `SE` (smoke exhaust duct, mã sẵn có của `HVACNORM`/`DuctLineCore`) → **thông gió sự cố** (đã xác nhận 01/12: `SE` = thông gió sự cố; nếu người dùng muốn tách hút khói thì thêm mã `EV`); `PE` (process exhaust duct, mã sẵn có trong `HVACNORM`; đã xác nhận 01/12) → **hút khí
  thải dây chuyền sản xuất**; `PA` (tăng áp thang) → cấp gió. Mạng chưa có tag `HVACNORM` hoặc layer lạ: preset do người dùng
  chọn trong dialog. Preset là mặc định theo mã; người dùng luôn đổi được cho từng mạng.
- Vai trò: đoạn có lưu lượng ≥ 50% gốc = chính; đoạn lá nối miệng gió = nhánh cuối; còn lại = nhánh.
- Công thức (độc lập CAD): đường kính tương đương Huebscher `De = 1,30·(ab)^0,625 / (a+b)^0,25`; tổn áp
  `Δp/L = f/De · ρ·v²/2`, `v = Q/(π·De²/4)`; hệ số ma sát Colebrook lặp
  `1/√f = −2·log10(ε/(3,7·D) + 2,51/(Re·√f))`; ε = 0,09 mm (thép mạ kẽm), ρ = 1,2 kg/m³, ν = 1,5e-5 m²/s.
- Chọn cỡ chữ nhật mỗi đoạn: duyệt chiều cao H (từ min đến **chiều cao tối đa**, theo bước), với mỗi H lấy W nhỏ nhất sao cho
  `Δp ≤ R`, `Q/(W·H) ≤ v_max`; chọn diện tích nhỏ nhất, khi gần bằng thì ưu tiên tỷ lệ cạnh gần 2:1. **Chiều cao tối đa
  (trần giả thấp) là ràng buộc cứng và có ưu tiên hơn tỷ lệ cạnh** (quyết định 30/11): nếu tỷ lệ cạnh > 4 (ngưỡng cảnh báo,
  đổi được) mà vẫn là phương án duy nhất trong chiều cao cho phép thì **chỉ cảnh báo ⚠** trong bảng, không loại, không đổi H. Chạy từ lá về gốc để **cỡ
  không bao giờ nhỏ đi về phía gốc** (như `DrainSizing`). "Giữ chiều cao dọc tuyến" (mặc định bật, thực hành phổ biến, chưa
  xác nhận): ưu tiên H của đoạn trên nếu W vẫn đạt.
- Cỡ tròn (tuỳ chọn "tròn"): lấy `De` từ `Δp` và vận tốc, làm tròn lên dãy EN 1506 (63…1250, **chưa xác nhận**; 14/12 người dùng chốt dãy 100…1250 bước 50 mm, `docs/SIZING_TABLE_EDIT_PLAN.md`).
- Bước cỡ chữ nhật: **50 mm đến 1000, 100 mm trên 1000** (chưa xác nhận); cỡ nhỏ nhất 150 mm; chiều cao tối đa và bề rộng
  tối đa tuỳ chọn (như "Restrict Height/Width" của Revit; mặc định không giới hạn, người dùng nhập theo dự án, Q2).
  Cỡ mới thiếu trong template do code hiện có **nhân bản từ template**, nên dãy nào cũng chạy được.
- Chưa dùng static regain (khó và hiếm ở dự án này).

**Lưu lượng từng miệng gió, theo thứ tự ưu tiên** (đọc bởi `TerminalReader`, mục dưới):

1. Block đặt tại đầu lá (bán kính mặc định 400 mm): số CMH / m3/h / L/s trong tên block hoặc trong chữ của định nghĩa
   block (cách `Supply Hepa_*`, `FCU-n kW`, `AHU-nn`, `Fan nnnnCMH` đang có).
2. Chữ TEXT/MTEXT gần đầu lá (bán kính 600 mm) có dạng `500 CMH`, `250 L/s`.
3. Nhập tay trong bảng; nút "Điền hàng loạt" (một giá trị cho các lá chưa có; Q3).
4. Từ tải phòng (`HVACAI_LOAD`): `Q = kW_s·1000/(1,2·1,006·ΔT)`, ΔT 8–10 K, SHR 0,75–0,8 (**chưa xác nhận**; `HVACLOAD`
   chỉ cho kW tổng, chưa tách hiển nhiệt). Để giai đoạn sau.

Quạt/AHU gốc có CMH thì hiện "lệch %" so với tổng miệng gió, cảnh báo khi lệch quá 10%; tuỳ chọn "co lưu lượng miệng gió theo
quạt" (mặc định tắt). **Không thêm bảng catalogue Daikin** (quyết định 30/11: người dùng không có bảng lưu lượng theo model, chỉ một số block của
template mang chữ lưu lượng): nguồn chỉ là chữ trong block/tên block → chữ gần đầu lá → nhập tay (có điền hàng loạt).

**Nhãn và BOQ.** Cỡ nằm trong tên block `REC_WxH` nên `HVACQTO` đếm tự động, không sửa `HVACQTO`. Ghi thêm xdata
`HVACAI_FLOW` [1040 m3/h][1040 Pa/m][1040 m/s] trên block ống vẽ ra (để lệnh kiểm sau này đọc), và tuỳ chọn nhãn
`500x400 / 3600 CMH` trên layer có sẵn `EIA_1 Airflow+velocity` (mặc định tắt, đơn vị m3/h theo Q4).

**File.** Mới: `FluidMathCore.cs` (Colebrook, Darcy, Huebscher, tính chất khí/nước), `FlowTreeCore.cs` (cây dòng chảy chung:
nút, cạnh, lá, cộng dồn lưu lượng, vai trò), `DuctSizingCore.cs` (cài đặt + `DuctSizer`), `DuctSizingUi.cs` (session như
`RefrigSizingUi`), `DuctSizingSettingsForm.cs`, `TerminalReader.cs` (đọc CMH/kW/LPM từ block, chữ, xdata; dùng chung với B).
Sửa: `DuctLineCore.cs` (tách `BuildTree` khỏi `Plan`, nhận cỡ theo cạnh), `HvacDuctLine.cs` / `DuctLineForm.cs` (chế độ và
bảng), `DuctLineWriter.cs` (xdata `HVACAI_FLOW`, nhãn), `BridgeHandlers.cs` (xem mục 7).

### 3.B Tính cỡ ống nước lạnh / giải nhiệt (lệnh mới `HVACWATERSIZE`)

**Chọn chỗ đặt.** Chưa có lệnh vẽ ống CHW, và người dùng thường đã có đường nét đơn (tự vẽ hoặc từ `HVACNORM`). Đề xuất
**lệnh mới `HVACWATERSIZE`** (đặt tên theo `HVACPIPESIZE`/`HVACREFRIG`): không đổi hình học, chỉ tính cỡ rồi đưa các đoạn lên
layer cỡ như `HVACPIPESIZE` đã làm. Không thêm vào `HVACPIPESIZE` (lệnh đó là chọn cỡ tay, một tuyến, đã nghiệm thu
cách đây lâu), không bắt buộc `HVACNORM`.

**Luồng:**

1. Chọn LINE/LWPOLYLINE của **một mạng** (cấp hoặc hồi), bấm đầu nhà máy (chiller / header / bơm).
2. Dialog thiết lập: loại dịch vụ (CHWS/CHWR, CWS/CWR, HWS/HWR), ΔT, tiêu chí.
3. `SizingForm` (tái dùng nguyên): hàng "đơn vị" = đầu cuối FCU/AHU với kW (ô số), hàng "đoạn ống" = đoạn có cỡ DN chọn
   được, tổng cột "kW / m3/h", ô sửa tay có dấu ✎. Header combo = ΔT (4…8 K).

```
+- Cỡ ống nước lạnh CHWS ---------------------------------------------+
| ΔT [5 K v]  Tổng 128 kW = 22.0 m3/h   Tiêu chí: ≤DN50 v≤1.2 m/s; >DN50 ≤400 Pa/m, v≤3 |
| Đầu cuối  Nguồn            kW                                         |
|  F1  block Water-FCU 2.2 KW  2.2                                      |
|  F2  nhãn HVAC-NAME...       7.1                                      |
|  A1  block AHU-04            15 (nhập tay)                            |
| Đoạn  Tổng kW  m3/h  Cỡ tự động  Cỡ dùng   v(m/s)  Pa/m  Ghi chú      |
|  S1   128      22.0   DN80        DN80      1.28    224               |
|  S2   2.2      0.38   DN15 ✎→DN20 DN20      0.31    92  tối thiểu DN20 |
| [Tính lại] [Áp dụng: đưa ống lên EIA_1 CHWS DN<n>] [Huỷ]              |
+----------------------------------------------------------------------+
```

4. Áp dụng: cắt đường tại chỗ đổi cỡ bằng `PipeRunFinder.PlanSplits` + `PipeDrawingLibrary.ApplyRun` (cơ chế
   `HVACPIPESIZE`, đã chạy; layer CHWS/CHWR DN có trong template, loại khác do lệnh tạo). Một nhóm Undo; Huỷ không ghi gì.
   Nhãn `DN50` (tuỳ chọn, kèm `12,4 m3/h`) lên `EIA_1 PIPE ANNOTATIONS`, dùng `SizeLabels.TryPlace` có sẵn.

**Tính toán (mặc định, sửa được).**

- Lưu lượng: `Q[L/s] = kW/(ρ·cp·ΔT)`, ρ = 999,7 (10 °C), cp = 4,192; **ΔT 5 K → 0,0477 L/s mỗi kW (0,1718 m3/h mỗi kW)**.
  Khi block có sẵn LPM/m3/h thì lấy số đó (template `Water-FCU` đã khớp). Nước giải nhiệt: nhiệt thải `≈ kW·(1+1/COP)`, ΔT
  5 K (32/37 °C) (**chưa xác nhận**). Hệ số đồng thời mặc định 1,0 (**chưa xác nhận**).
- Tiêu chí (**theo ASHRAE, quyết định 30/11**): ống **≤ DN50: chỉ giới hạn vận tốc ≤ 1,2 m/s** (không giới hạn tổn thất);
  ống **> DN50: tổn thất ≤ 400 Pa/m VÀ vận tốc ≤ 3 m/s** (cả hai phải đạt); nhánh nhỏ tối thiểu DN20; ghi chú khi
  v < 0,6 m/s. DN50 tính vào nhóm "≤ DN50". Các ngưỡng nằm trong dialog, sửa được.
- Darcy + Colebrook, thép ε 0,045 mm, ν nước 1,307e-6 m²/s; đường kính trong **Schedule 40** (mm): DN15 15,7; 20 20,8;
  25 26,7; 32 35,1; 40 40,9; 50 52,6; 65 62,7; 80 78,0; 100 102,4; 125 128,3; 150 154,2; 200 202,7; 250 254,5; 300 303,3.
  Cấp = hồi cùng cỡ. Cỡ tăng không bao giờ nhỏ đi về phía nhà máy.
- Lưu lượng tối đa mỗi cỡ theo tiêu chí trên (m3/h; **tính bằng script Python** theo Darcy + Colebrook với ε, ν, ρ và ID
  ở trên, tìm nhị phân; test C# phải tính lại từ công thức, không chép số):

  | DN | 15 | 20 | 25 | 32 | 40 | 50 | 65 | 80 | 100 | 125 | 150 | 200 | 250 | 300 |
  |---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
  | m3/h | 0,836 | 1,468 | 2,419 | 4,180 | 5,676 | 9,387 | 16,78 | 29,99 | 61,73 | 112,1 | 182,1 | 348,5 | 549,4 | 780,3 |
  | v (m/s) | 1,2 | 1,2 | 1,2 | 1,2 | 1,2 | 1,2 | 1,51 | 1,74 | 2,08 | 2,41 | 2,71 | 3,0 | 3,0 | 3,0 |
  | Pa/m | 1504 | 1048 | 763 | 540 | 445 | 325 | 400 | 400 | 400 | 400 | 400 | 349 | 265 | 215 |
  | giới hạn | v | v | v | v | v | v | Pa/m | Pa/m | Pa/m | Pa/m | Pa/m | v | v | v |

  Đến DN50 vận tốc 1,2 m/s quyết định (tổn thất ở DN15-DN40 vượt 400 Pa/m là hệ quả của tiêu chí ASHRAE chỉ giới hạn vận
  tốc cho ống nhỏ; nêu trong ghi chú của bảng); DN65-DN150 bị tổn thất 400 Pa/m chặn; DN200 trở lên chạm trần 3 m/s.

**Lấy kW đầu cuối.** `TerminalReader` (dùng chung với A) mở rộng `RefrigCapacityReader`: tên block có `n kW`
(`Water-FCU 2.2 KW`, `Water Cassette Unit_2.5 kW`), chữ trong block (`15 kw`, `6.32 LPM`), xdata `HVACAI_PLACED`, nhãn
`HVAC-NAME OF EQUIPMENTS`. Đầu cuối = lá của cây có block thiết bị trong bán kính nối; lá không có block hiện trong bảng
"chưa có kW" để nhập.

**BOQ.** Ống lên layer `EIA_1 CHWS DN<n>` nên `HVACQTO` ra dòng ống thép theo DN như hiện nay (quy tắc CHWS/CHWR = thép).
Không sửa `HVACQTO`; test bằng `qto` trên đầu ra.

**File.** Mới: `WaterSizingCore.cs` (bảng ID Sch40, tiêu chí, `WaterSizer` trên `FlowTree`), `HvacWaterSize.cs` (lệnh),
`WaterSizingUi.cs` (session), `WaterSizeSettingsForm.cs`. Dùng lại: `PipeNetwork`/`PipeRunFinder` (đồ thị hàn mối, không
dời hình), `PipeDrawingLibrary`, `SizingForm`, `FluidMathCore`, `FlowTreeCore`, `TerminalReader`. Sửa: không (ngoài danh sách
lệnh trong `CLAUDE.md`).

### 3.C Duyệt phòng, hộp kỹ thuật, tường (HVACROOMS)

**Quyết định kiến trúc** (lý do ở mục 2): bản nháp là **đối tượng thật** trên layer `HVAC-ROOM-DRAFT` (không in, màu xanh
lá; hộp kỹ thuật màu 6), kèm xdata `HVACAI_ROOMDRAFT` [id][kind][name][source auto|user]. Người dùng sửa bằng grip, PEDIT,
STRETCH, vẽ PLINE khép kín trên layer đó (hàng mới tự hiện trong danh sách). Palette không modal bên cạnh bản vẽ làm danh
sách, đổi tên/loại, làm sáng, zoom. Nhãn "tên / diện tích" hiện bằng transient (không ghi), nên đổi tên là thấy ngay.

**Luồng:**

1. `HVACROOMS` như cũ đến hết Python. Thay vì preview + Yes/No: một nhóm Undo ghi các bản nháp, mở palette, lệnh kết thúc.
   (Dialog `RoomsSettingsForm` thêm "Duyệt: [palette / nhanh]"; "nhanh" = luồng Yes/No cũ, giữ để tương thích test.)
2. Người dùng duyệt:

```
+- HVAC: duyệt phòng (24 phòng, 3 hộp KT, 612.4 m2) ------------[x]-+
| Lọc: [ tất cả v ]  Hiện chỗ đã bít cửa [x]                        |
|  #   Tên              Loại    m2     Cờ                           |
|  R1  Văn phòng 1      phòng   42.1                                |
|  R2  Sảnh             phòng   188.0  ⚠ lớn, có thể dính 2 phòng   |
|  R3  (chưa tên)       phòng   9.4    ⚠ thiếu tên                  |
|  R4  WC               phòng   12.0   ⚠ lệch nhãn DT 18 m2         |
|  H1  HKT              hộp KT  1.6                                 |
|  U1  (người dùng vẽ)  phòng   30.2                                |
| [Zoom] [Đổi tên] [Phòng/Hộp KT] [Xoá] [Thêm từ polyline...]       |
| [Tính lại diện tích] [Tính lại từ tường...]                       |
| Nhắc: sửa đường bao bằng grip trong bản vẽ.   [Ghi] [Huỷ]         |
+--------------------------------------------------------------------+
```

3. Rê chuột lên một dòng (`CellMouseEnter`) hoặc chọn dòng (nhấp, mũi tên): phòng đó **sáng** (viền trắng đậm + tô mờ,
   transient). Chọn dòng cũng đặt vùng chọn trước (`SetImpliedSelection`) để grip hiện ngay. Nhấp đôi: zoom tới phòng.
   Chọn đối tượng trong bản vẽ thì dòng tương ứng sáng theo (`ImpliedSelectionChanged`; có thể để giai đoạn sau).
4. **Ghi**: một lệnh ẩn, một nhóm Undo: mỗi polyline nháp đổi sang layer `HVAC-ROOM` (hộp KT màu 6), xdata
   `HVACAI_ROOMDRAFT` đổi thành `HVACAI_ROOM` (id, kind, **tên người dùng sửa**, diện tích **tính lại từ hình đã sửa**),
   tạo nhãn trên `HVAC-ROOM-TEXT`, xoá phòng cũ cùng vùng như hôm nay (`RoomsWriter`: tách `AddRoom` thành `AddOutline` +
   `AddLabel`). **Huỷ**: xoá các bản nháp (một nhóm Undo), không động gì khác.

**Tường.** `HVACROOMS` chỉ xuất phòng và hộp KT, không xuất tường. Người dùng thấy sai vì: cửa/khe hở bị bít sai, hai
phòng dính nhau, phòng rò ra ngoài. Đề xuất, theo giá trị:

- Python ghi thêm `bridges` vào `rooms.json` (các đoạn đã bít: `[x1,y1,x2,y2]`, tối đa 500; trường mới, tương thích
  ngược) và palette vẽ chúng bằng transient **đỏ nét đứt** ("chỗ chương trình đã bít, kiểm tra"; bật/tắt).
- Cờ ⚠ theo dòng (tính trong C#, không cần Python): diện tích khác nhãn `DT. x M2` quá 15% (`RoomItem.LabelAreaM2` đã có),
  phòng rất lớn / rất nhỏ, thiếu tên, hộp KT không có dấu X.
- Sửa tường: người dùng vẽ đường lên `HVAC-ROOM-SPLIT` (đã có) rồi bấm **"Tính lại từ tường"**: chụp lại cùng vùng chọn, chạy
  lại Python, **giữ** các phòng người dùng đã sửa/thêm (`source=user` hoặc hình đã đổi), thay các phòng tự động còn lại. Dòng chỉ đổi tên: tên
  sang phòng tìm lại (Q18); phòng tìm lại chồng một phần lên dòng được giữ: thêm, cờ ở cả hai (Q19).
  Phần này phức tạp nhất, đặt ở giai đoạn C3.

**Khi có chuyện bất thường** (mọi trường hợp đều an toàn vì trạng thái nằm trong bản vẽ):

| Tình huống | Hành vi |
|---|---|
| Đóng palette bằng [x] | Bản nháp còn nguyên; thông báo "mở lại bằng `HVACREVIEW`". |
| Chạy `U` | Hoàn tác ghi nháp/sửa/ghi: palette thấy sự kiện `ObjectErased/Appended`, tự làm mới (đợi timer 250 ms, không mở đối tượng trong handler). Hết bản nháp thì palette đóng. Sau `U` của bước Ghi, bản nháp hiện lại và `HVACREVIEW` mở lại được. |
| Xoá một bản nháp bằng `E` | Dòng biến mất (= "Xoá"). |
| Vẽ polyline kín trên layer nháp | Thành dòng mới `U1` tên trống, cờ ⚠. |
| Đổi sang / mở / đóng bản vẽ khác | Phiên theo từng `Database`; palette gắn với bản vẽ đang hoạt động (`DocumentActivated`), không hiện bản nháp của bản vẽ khác. Đóng bản vẽ: bản nháp vẫn lưu theo file (layer không in); mở lại, `HVACREVIEW`. |
| Chạy lại `HVACROOMS` khi còn bản nháp | Hỏi `[Tiếp tục duyệt/Bỏ nháp và tìm lại]`. |
| Người dùng đang giữa một lệnh khác | Nút Ghi/Xoá/Thêm xám; làm sáng và zoom vẫn dùng được. |
| Lưu bản vẽ khi còn nháp | Được phép (layer không in); không chặn việc lưu, chỉ ghi chú trong hướng dẫn. |

**Lựa chọn giao diện: PaletteSet** (neo cạnh bản vẽ, nhớ vị trí, chuẩn AutoCAD) với dự phòng là form không modal
`Application.ShowModelessDialog` (cũng có trong ZWCAD). Bọc sau `ReviewHost` để đổi được; kiểm bằng spike ở giai đoạn P0
(mục 6) trước khi viết phần còn lại.

**File.** Mới: `ReviewCore.cs` (mô hình phiên duyệt không CAD: dòng, thao tác đổi tên/loại/xoá/thêm, cờ, hàng đợi thao tác;
kiểm được bằng console), `ReviewHost.cs` (chọn palette / form / chế độ test, tách khỏi mã gọi AutoCAD bằng
`NoInlining` như `DialogHost`), `ReviewPalette.cs` (control WinForms: lưới, nút, sự kiện rê/chọn; **không** link vào
project `accoreconsole`), `RoomsReview.cs` (ghi nháp, ghi/huỷ, làm mới từ bản vẽ, transient), `HvacReview.cs` (lệnh
`HVACREVIEW` mở lại và lệnh ẩn `HVACREVIEWDO`). Sửa: `HvacRooms.cs` (rẽ nhánh duyệt/nhanh), `RoomsWriter.cs` (tách hàm,
ghi nháp), `RoomsSettingsForm.cs`/`RoomsCore.cs` (tuỳ chọn, hằng số layer, `bridges`), `PipeTransients.cs` (nét dày, tô mờ),
`arch_rooms.py` (trường `bridges`).

### 3.D Duyệt tải và dàn lạnh (lệnh mới `HVACLOADUNITS`)

**Một palette, một bảng theo phòng** (tải và dàn lạnh là một chuỗi cho mỗi phòng; hai palette bắt người dùng nhìn qua lại).
Lệnh mới `HVACLOADUNITS`; `HVACLOAD` và `HVACPLACEUNITS` giữ nguyên (nhanh, tương thích bản vẽ/test/cầu nối hiện có).

**Luồng:**

1. Chọn phòng (hoặc tất cả `HVAC-ROOM`). Python chạy `heat_load.py` như `HVACLOAD` (phân loại theo tên, bảng W/m²,
   hệ số an toàn); `UnitOperation.DefaultPlans` chọn model; `UnitPlacementWriter` đặt dàn lạnh **nháp**: block thật
   `FCU-CAS-n kW` trên layer thật, kèm tag xdata `HVACAI_UNITDRAFT` (cùng cấu trúc `HVACAI_PLACED`). Người dùng dùng
   MOVE/ROTATE bình thường.
2. Palette:

```
+- HVAC: duyệt tải & dàn lạnh (12 phòng, 96.4 kW, 14 dàn) -----[x]-+
| ⚠ W/m2 là GIÁ TRỊ TẠM.   Hệ số an toàn [1.10]                     |
|  Phòng         Loại v        m2    W/m2   kW    Model     SL    |
|  Văn phòng 1   Văn phòng v   42.1  [140]   6.5   FCU-CAS-7.1 1  |
|  Sảnh          Sảnh v       188.0  [110]  22.7   FCU-CAS-11.2 2 |
|  WC            Không làm lạnh  12.0  -      0    -         0    |
| [Zoom] [Chọn lại model] [Bỏ phòng này] [Đặt lại dàn]             |
| Dàn đã di chuyển: 3 (giữ nguyên khi đổi tải)   [Ghi] [Huỷ]       |
+--------------------------------------------------------------------+
```

3. Rê/chọn dòng: **phòng và các dàn lạnh của nó đều sáng** (viền phòng + khung thân dàn). Nhấp đôi: zoom.
4. Sửa ô loại / W/m² / kW: tính lại kW ngay bằng `LoadCore.Compute` (cùng công thức Python; thêm `LoadCore.Classify` phản ánh
   `heat_load.classify`, test chéo bằng vector), rồi chọn lại model bằng `UnitSelector.Choose`. Sửa Model/Số lượng: đánh
   dấu "ghim", đặt lại dàn của phòng đó. Nếu người dùng đã dời/xoay dàn của phòng thì hỏi trước khi đặt lại (so với toạ độ
   đặt ban đầu lưu trong xdata nháp).
5. **Ghi** (một nhóm Undo, lệnh ẩn): Python chạy **một lần cuối** với loại và W/m² người dùng chọn (thêm
   `w_per_m2_override` theo phòng vào `heat_load.py` và `LoadRoomIn`, trường mới, tương thích), `LoadWriter` ghi
   `HVACAI_LOAD` + dòng "x.x kW" lên nhãn + CSV như `HVACLOAD`; dàn nháp đổi tag thành `HVACAI_PLACED` tại chỗ (giữ vị trí
   người dùng đã chỉnh). **Huỷ**: xoá dàn nháp, không ghi tải.
6. Bảng dùng chung các tình huống bất thường như C (U, xoá, đóng, đổi bản vẽ, chạy lại).

**File.** Mới: `LoadUnitsReview.cs` (phiên, cột, tính lại, ghi/huỷ, transient dàn lạnh), `HvacLoadUnits.cs` (lệnh).
Dùng lại: `ReviewCore/ReviewHost/ReviewPalette/HvacReview` của C (cột theo "chế độ"), `LoadOperation`, `UnitOperation`,
`UnitPlacementWriter` (thêm tuỳ chọn tag nháp). Sửa: `LoadCore.cs` (`Classify`, `w_per_m2_override`), `heat_load.py`,
`UnitPlacementWriter.cs`.

## 4. AutoCAD và ZWCAD

Mã nguồn vẫn viết theo AutoCAD; `ZwMap.targets` đổi `Autodesk.AutoCAD` thành `ZwSoft.ZwCAD`, nên các API dưới đây chỉ cần
tồn tại bên ZWCAD với **cùng tên**. Kiểm bằng load reflection-only `D:\ZWCAD\ZwManaged.dll` và `ZwDatabaseMgd.dll`
(30/11, 6003 kiểu; nhật ký ở thư mục nháp, không đụng tiến trình ZWCAD nào đang chạy):

| API cần dùng | ZWCAD (reflection) | Còn cần kiểm khi chạy |
|---|---|---|
| `Windows.PaletteSet` (`Add(String,Control)`, `Style`, `Dock`, `KeepFocus`, `Visible`, `Size`, `PaletteSetDestroy`, `StateChanged`, ctor `(String,Guid)`) | **Có**, kiểu `ZwSoft.ZwCAD.Windows.PaletteSet`; `PaletteSetStyles`, `DockSides` có | Hiện và neo đúng; DataGridView WinForms hoạt động; nhận phím/nhấp mà không cướp focus dòng lệnh (R1, R9) |
| `Application.ShowModelessDialog` / `ShowModelessWindow` (dự phòng) | **Có** | R1 nếu phải dùng |
| `Entity.Highlight/Unhighlight` (+ `FullSubentityPath`) | **Có** (không dùng ở v1) | Không cần |
| `TransientManager` (Add/Update/EraseTransient) | **Có** (đã dùng ở `PipeTransients`) | Hiện thấy và vẫn còn sau regen/zoom (R3) |
| `Editor.UpdateScreen`, `Regen`, `GetCurrentView`, `SetCurrentView(ViewTableRecord)` | **Có** (không có `Zoom*` trong `Editor`, giống AutoCAD) | Zoom từ UI ngoài lệnh dưới `LockDocument` (R4) |
| `Editor.SetImpliedSelection(ObjectId[])`, `SelectImplied` | **Có** | Grip hiện sau khi chọn từ palette (R7) |
| `Document.ImpliedSelectionChanged`, `CommandWillStart/Ended/Cancelled/Failed`, `LockDocument()`, `SendStringToExecute` | **Có** | Số lần bắn và thứ tự (R5, R6) |
| `Database.ObjectModified/ObjectErased/ObjectAppended/ObjectReappended/ObjectUnappended` | **Có** | Bắn khi sửa bằng grip, `E`, `U` (R6) |
| `DocumentCollection.DocumentActivated/DocumentToBeDestroyed/DocumentToBeDeactivated/DocumentBecameCurrent` | **Có** | R8 |
| `Application.Idle` | **Có** (lớp `Core.Application`; cầu nối đã dùng, suite `bridge`) | Không |
| `Editor.Rollover`, `Editor.PointMonitor` | **Có** | Không dùng ở v1 |

Những chỗ ZWCAD khác đã biết (`CLAUDE.md`, "ZWCAD 2026"; facts in `docs/TESTING.md`) và cách tránh:

- `SendStringToExecute` bỏ dấu xuống dòng đầu **khi có lệnh đang chạy dưới script**: chuỗi của palette (`_.HVACREVIEWDO `)
  không có dấu xuống dòng và chỉ gửi khi `CMDACTIVE` = 0, đúng như cầu nối (kết quả ZWCAD: bắt đầu sau ~0,02 s). Test
  scripted gọi thẳng tên lệnh trong script, không đi qua `SendStringToExecute`.
- `PointMonitor` trong ZWCAD cho vị trí chuột thật: kế hoạch không dùng.
- Xdata đặt **sau** `AppendEntity` (database phụ báo `eRegappIdNotFound` nếu đặt trước): mọi writer mới tuân theo (đã là quy tắc
  của `RoomsWriter`).
- Hộp "Missing SHX Files" chặn script: test dùng bản vẽ dựng từ `Database` trống như các scenario hiện có.
- `accoreconsole` **không có** `Windows.PaletteSet` (nằm trong `acmgd`): `ReviewPalette.cs` không được link vào
  `tests/*AcadTests`; chế độ test của `ReviewHost` không tạo palette, chạy `ReviewCore` trực tiếp (mục 5).

**Kiểm tra lúc chạy còn nợ** (spike P0 làm được R1, R3, R4, R5 ở mức tự động trong một `ZWCAD.exe` riêng của runner; R2, R6,
R7, R9, R10 cần tay người dùng, thêm vào `docs/MANUAL_TESTS.md` sau):

- R1 palette hiện/neo/đóng trên cả hai CAD; R2 `CellMouseEnter` bắn khi chuột nằm trên palette lúc bản vẽ đang có focus;
- R3 transient nhìn thấy, vẫn đúng sau pan/zoom/regen; R4 `SetCurrentView` zoom từ UI; R5 nút gọi được lệnh ẩn;
- R6 sự kiện database khi sửa bằng grip, `E`, `U`; R7 chọn từ palette rồi grip hiện; R8 đổi/đóng bản vẽ;
- R9 sau khi bấm palette, gõ lệnh ở dòng lệnh được ngay; R10 (tuỳ chọn) `-BOUNDARY` cho nút "bấm điểm trong phòng".

## 5. Kiểm thử

**Lõi (console, không CAD; chạy trong `tests/run-core-tests.ps1`).** Mở rộng project có sẵn thay vì tạo project mới
(`PipeCoreTests` cho `FluidMath`, `FlowTree`, `WaterSizing`; `DuctCoreTests` cho `DuctSizing`; `RoomsCoreTests` cho
`ReviewCore` và cờ; `LoadCoreTests` cho `Classify` và `w_per_m2_override`). Giá trị kiểm (đã tính độc lập bằng Python,
test phải tính lại từ công thức, không chép số):

| Kiểm | Kỳ vọng |
|---|---|
| Ống gió 1000 L/s trong 500x400 | v = 5,00 m/s; De = 488,1 mm; f = 0,01734; Δp = 0,609 Pa/m |
| Ống nước DN100 (ID 102,4), 30 m3/h | v = 1,012 m/s; f = 0,02076; Δp ≈ 103,7 Pa/m |
| Lưu lượng nước ΔT 5 K | 0,0477 L/s mỗi kW; FCU 2,2 kW → 6,30 LPM (block template ghi 6,32) |
| Lưu lượng tối đa theo cỡ (≤DN50: v ≤ 1,2; >DN50: 400 Pa/m và v ≤ 3) | 0,836 / 1,468 / 2,419 / 4,180 / 5,676 / 9,387 / 16,78 / 29,99 / 61,73 / 112,1 / 182,1 / 348,5 / 549,4 / 780,3 m3/h cho DN15…DN300 (mục 3.B) |
| Chọn cỡ nước | kW tăng thì DN không giảm; cỡ về phía nhà máy không nhỏ hơn cỡ nhánh; DN tối thiểu của nhánh cuối; ghi tay thắng cỡ tự động |
| Preset gió | mã SA/OA/MA, RA/EA/TA/KE, SE, PE → đúng preset; sự cố: trần v 20 (chính) / 15 (nhánh); sản xuất: 10; mọi đoạn v ≤ trần của preset (và vai trò) |
| Chọn cỡ gió | Δp ≤ R và v ≤ v_max cho mọi đoạn; chiều cao tối đa (nếu đặt) không bao giờ bị vượt, kể cả khi tỷ lệ cạnh > 4 (khi đó chỉ có cờ cảnh báo); cỡ không nhỏ đi về phía gốc; "giữ chiều cao" giữ H khi đạt; khi lưu lượng tăng gấp đôi, diện tích không giảm |
| Cây dòng chảy | lưu lượng gốc = tổng lá; mạng có vòng / phần rời được báo; lá không có số liệu bị đánh dấu |
| `Classify` C# so với Python | cùng loại cho cùng danh sách tên (vector chung từ `heat_load_table.json`) |
| `ReviewCore` | đổi tên/loại/xoá/thêm; làm mới từ danh sách đối tượng (dòng mất khi xoá, dòng mới khi vẽ); cờ ⚠ đúng ngưỡng; hàng đợi thao tác theo thứ tự |
| Locale | chạy dưới en-US, vi-VN, tr-TR như các lõi khác (dấu thập phân) |

**Python** (`tests/test_arch_rooms.py`, `tests/test_heat_load.py`): trường `bridges`; `w_per_m2_override`.

**Ghi vào bản vẽ (scripted, hai CAD).** Thêm scenario trong `tests/Scripted` (cùng cách hiện có: dựng bản vẽ từ `Database`
trống, dump, so khớp hai CAD trong 0,01 mm):

- `ductline_sized`: `HVACDUCTLINE` chế độ tính; kỳ vọng cỡ khớp bảng (tính tay), `HVACAI_FLOW`, số block; `HVACQTO` ra dòng
  ống gió theo cỡ mới;
- `watersize`: `HVACWATERSIZE` trên mạng CHWS có block `Water-FCU`; ống lên `EIA_1 CHWS DN<n>`, cắt đúng chỗ đổi cỡ, nút
  tee; `HVACQTO` ra ống thép theo DN;
- `rooms_review`, `loadunits_review`: chế độ test điều khiển duyệt (dưới), kết quả phải **giống từng byte** dump của
  `rooms` / `load` + `units` (đường dẫn nhanh) khi không có sửa, và đúng kỳ vọng khi có sửa;
- `bridge_rooms_review`: `propose_rooms` mở duyệt, `cad_result`, rồi commit.

**Chế độ test cho duyệt không modal.** Biến `HVACAI_TEST_REVIEW` (đường dẫn một JSON, chỉ ở `HVACAI_TEST=1`) liệt kê thao tác
theo thứ tự: `rename R3 "Văn phòng"`, `shaft R2`, `delete R5`, `add_polyline [[x,y],...]`, `move_vertex R1 0 x y`,
`set_type R2 office`, `set_wm2 R3 140`, `set_model R4 71 2`, rồi `commit` hoặc `cancel`. `ReviewHost` ở chế độ test:

- trong `accoreconsole`: không tạo palette, chạy chuỗi thao tác đồng bộ bằng `ReviewCore` + đường ghi thật, rồi commit;
- trong ZWCAD (có giao diện): tạo **palette thật** (hoặc form), điều khiển bằng mã (chọn dòng, `PerformClick`), commit; dump
  phải trùng dump của `accoreconsole` → kiểm được cả mã palette lẫn tương đương hai CAD;
- `HVACAI_TEST_ANSWER` giữ nghĩa cũ: `yes` = commit ngay không sửa, `no`/`esc` = huỷ. Không đặt thì chạy chuỗi từ
  `HVACAI_TEST_REVIEW`; không đặt cả hai thì mở palette thật như người dùng.

**Cầu nối** (`tests/BridgeCoreTests`): `Step...ArgsTests` thêm `review` bool; `--fake-server` giả lập `review_open` và
`cad_result`; `run-replay.ps1` và suite `bridge` của ZWCAD: `propose_rooms` với `review` → `review_open` → commit tự động
(test) → `cad_result` = `committed` với số phòng; Python `test_bridge.py` thêm tình huống review; `run-e2e-real.ps1`
(`rooms_chain`) chạy ở chế độ review với commit tự động.

**Còn thử tay** (ghi vào `docs/MANUAL_TESTS.md` khi làm): rê chuột làm sáng, nhấp đôi zoom, sửa grip rồi Ghi, `U` sau Ghi,
đóng palette rồi `HVACREVIEW`, hai bản vẽ, phím gõ ở dòng lệnh, và nhìn bố cục palette trên cả AutoCAD và ZWCAD; với A/B:
xem cỡ có hợp lý với bản vẽ thật (người dùng/kỹ sư duyệt các con số mặc định).

## 6. Thứ tự làm (mỗi giai đoạn là một bộ commit riêng, xong và kiểm xong mới sang giai đoạn sau)

| GĐ | Nội dung | Độc lập? | Ước lượng |
|---|---|---|---|
| **P0** | Spike palette: `ReviewHost` + palette thử (lưới, rê/chọn làm sáng bằng transient, zoom, nút gọi lệnh ẩn) chạy trên AutoCAD 2023 và ZWCAD 2026 trong runner; ghi R1–R5. Quyết định palette hay form. | Đầu tiên cho C, D | 0,5 session |
| C1 | Duyệt phòng: `ReviewCore`, bản nháp, palette, ghi/huỷ, cờ, `HVACREVIEW`; chế độ test; scenario `rooms_review` hai CAD | Sau P0 | 2 session |
| C2 | Cầu nối: `review_open`, `cad_result`, `propose_rooms review`, test cầu nối | Sau C1 | 1 session |
| C3 | `bridges` từ Python, vẽ chỗ bít, "Tính lại từ tường", "Thêm từ polyline" | Sau C1 | 1,5 session |
| D1 | `LoadCore.Classify` + `w_per_m2_override`; `HVACLOADUNITS` với palette (tái dùng C1); scenario | Sau C1 | 2 session |
| D2 | Cầu nối cho D (`propose_load_units`, `review_open`) | Sau D1, C2 | 0,5 session |
| A1 | `FluidMathCore`, `FlowTreeCore`, `DuctSizingCore` + test lõi (số ở mục 5) | **Song song được** với P0–D | 1 session |
| A2 | `TerminalReader`, UI bảng, tích hợp `HVACDUCTLINE`, `HVACAI_FLOW`, scenario `ductline_sized` | Sau A1 | 1,5 session |
| B1 | `WaterSizingCore` + test lõi | Sau A1 (dùng chung `FluidMath/FlowTree`) | 0,5 session |
| B2 | `HVACWATERSIZE`: lệnh, UI, ghi layer, scenario `watersize` | Sau B1, A2 (`TerminalReader`) | 1,5 session |
| E | Cầu nối cho A/B (`size_mode`, `propose_water_sizes`), `HVACDUCT` gợi ý cỡ lúc vẽ / `HVACDUCTCHECK` | Sau cùng, nếu cần | **Xong 01/12** (không làm gợi ý cỡ trong `HVACDUCT`: quyết định Q7) |

Tổng khoảng 12 session. Gợi ý thứ tự nếu ưu tiên theo mức đau của người dùng (phòng sai nhiều): P0 → C1 → C2 → D1 → rồi
A1/A2, B1/B2; C3 và D2 chen vào khi cần. Cập nhật `CLAUDE.md`, `AGENTS.md`, `docs/MANUAL_TESTS.md`, `docs/AI_BRIDGE_GUIDE.md`
ở cuối mỗi giai đoạn tương ứng, không làm trước.

## 7. Ảnh hưởng tới cầu nối AI / MCP

- **Bước duyệt không chờ Yes/No trong `HVACAIRUN`.** Tool mở duyệt (palette + bản nháp), rồi **trả ngay**
  `result {status:"review_open", review_id, rooms, shafts, ...}` và giải phóng hàng đợi (không giữ yêu cầu `running` hàng giờ
  trong lúc người dùng sửa, vì cầu nối chỉ chạy một yêu cầu một lúc). Kết thúc duyệt (Ghi / Huỷ / đóng bản nháp / `U`)
  được ghi vào log cầu nối và đọc bằng `cad_result(id)` với trạng thái `review_open`, `committed {written}`, `cancelled`,
  `abandoned`. Python trả cho AI lời dặn "người dùng đang duyệt trong CAD, đừng gọi bước kế; hỏi người dùng rồi gọi
  `cad_result`". Cần thêm vào `BridgeHub`/`BridgeQueue` một mục "kết thúc muộn" cho `id` đã trả (thay vì `finals` cố định).
- Cờ `review` (mặc định `true`) trên `propose_rooms` (và `propose_load_units` mới); `review:false` giữ luồng Yes/No cũ.
  `propose_loads`/`propose_units`/`propose_routes`/`propose_ductline` **không đổi** ở v1.
- Chế độ test: `HVACAI_TEST_ANSWER` / `HVACAI_TEST_REVIEW` như mục 5; `_Replay`/`_Serve` chạy chuỗi thao tác rồi commit
  trước khi trả `cad_result`.
- Tính cỡ cho AI (ống gió: `size_mode: "calculate"` + danh sách lưu lượng lá; nước: `propose_water_sizes`): **làm ở giai đoạn E
  (01/12)**, theo cách AI không bao giờ chọn cỡ: add-in mở đúng bảng A2 / B2 trong CAD cho người dùng sửa và Apply; AI chỉ đưa lưu lượng
  / tải, preset và cài đặt (xem mục 10, khối E).
- Quyền riêng tư: bản nháp và nhãn chỉ ở trong CAD; `numbers_only` vẫn bỏ tên phòng trong kết quả trả AI (tên người dùng
  sửa cũng vậy).

## 8. Rủi ro

- **Palette trên ZWCAD** chưa từng chạy ở dự án này: P0 chạy trước, có dự phòng là form không modal (chung `ReviewHost`).
- **Hover** (rê chuột) có thể không bắn khi palette không có focus: dự phòng là chọn dòng (nhấp/mũi tên) làm sáng; yêu cầu của
  người dùng "trỏ vào tên thì sáng" chỉ được xác nhận bằng tay (R2).
- **Sự kiện database** bắn nhiều lần trong một thao tác: gom bằng cờ + timer 250 ms; không mở đối tượng trong handler.
- **Số mặc định tính cỡ chưa có nguồn Việt Nam** (đã nêu từng chỗ): kết quả là đề xuất để kỹ sư duyệt, không thay thiết kế.
- Bản vẽ có nháp bị lưu: layer không in, và `HVACREVIEW` dọn/duyệt lại.

## 9. Quyết định 30/11 (người dùng đã duyệt)

Người dùng duyệt kế hoạch ngày 30/11/2026 **với tất cả đề xuất của bản nháp, trừ Q2, Q3, Q6** (chỉnh bên dưới). Cột 3 là câu trả
lời cuối; các chỗ khác trong kế hoạch đã sửa theo.

| # | Câu hỏi | Quyết định cuối |
|---|---|---|
| Q1 | Phương pháp và trần vận tốc ống gió | Như đề xuất: equal friction **0,8 Pa/m** (cấp, gió tươi), **0,65** (hồi, hút); trần v: chính 7, nhánh 5, nhánh cuối 3 m/s. |
| Q2 | Bước cỡ, tỷ lệ cạnh, chiều cao trần | Bước 50 mm đến 1000, 100 mm trên; nhỏ nhất 150; chiều cao tối đa bỏ trống, nhập theo dự án; giữ chiều cao dọc tuyến: bật. **Chỉnh: tỷ lệ cạnh ≤ 4 KHÔNG phải quy tắc cứng. Chiều cao tối đa (trần giả thấp) có ưu tiên hơn tỷ lệ cạnh; vượt tỷ lệ cạnh chỉ cảnh báo.** |
| Q3 | Nguồn lưu lượng miệng gió | Thứ tự: chữ trong block/tên block → chữ gần đầu lá → nhập tay (+ điền hàng loạt); "từ tải phòng" để sau. **Chỉnh: người dùng không có bảng lưu lượng theo model; chỉ một số block trong `MEP_DWT_3` có chữ lưu lượng. KHÔNG thêm bảng catalogue Daikin.** |
| Q4 | Đơn vị lưu lượng ống gió | Như đề xuất: **m3/h (CMH)**, nhãn `500x400 / 3600 CMH`. |
| Q5 | ΔT nước | Như đề xuất: lạnh **5 K**; giải nhiệt 5 K (32/37 °C), COP 5,0 để tính nhiệt thải. |
| Q6 | Tiêu chí ống nước (người dùng ghi "5") | **Theo ASHRAE** (chỉnh): ống **≤ DN50: v ≤ 1,2 m/s** (chỉ giới hạn vận tốc, không giới hạn tổn thất); ống **> DN50: ≤ 400 Pa/m VÀ v ≤ 3 m/s**. Tối thiểu **DN20** (như đề xuất), Schedule 40, hệ số đồng thời 1,0. |
| Q7 | `HVACDUCT` có tính cỡ lúc vẽ? | Như đề xuất: **không**. Tính cỡ ở `HVACDUCTLINE`; gợi ý cỡ / `HVACDUCTCHECK` để sau (giai đoạn E). |
| Q8 | Lệnh ống nước | Như đề xuất: lệnh mới **`HVACWATERSIZE`**. |
| Q9 | Palette hay form | Như đề xuất: **PaletteSet**, dự phòng form không modal nếu P0 thấy không ổn. |
| Q10 | Cầu nối: duyệt thay Yes/No | Như đề xuất: mặc định `review_open`; `review:false` giữ Yes/No. |
| Q11 | Tên layer nháp | Như đề xuất: `HVAC-ROOM-DRAFT`; dàn lạnh nháp là block thật có tag `HVACAI_UNITDRAFT`. |
| Q12 | "Tường" trong duyệt phòng | Như đề xuất: hiện chỗ đã bít + cờ cảnh báo; sửa bằng `HVAC-ROOM-SPLIT` + "Tính lại" (C3). |
| Q13 | Tải + dàn lạnh | Như đề xuất: một palette, lệnh mới `HVACLOADUNITS`. |
| Q14 | Thứ tự làm | Như đề xuất: P0 → C1 → C2 → D1 trước, sau đó A và B; A1 song song được. |
| Q15 | Luồng mặc định `HVACROOMS` | Như đề xuất: duyệt bằng palette; "nhanh" là tuỳ chọn. |
| Q16 | `w_per_m2_override` theo phòng | Như đề xuất: có (trường mới, tương thích ngược, có test). |
| Q17 | Thêm hai loại hệ gió (người dùng bổ sung 30/11) | **Thông gió sự cố**: ống chính tối đa **20 m/s**, nhánh tối đa **15 m/s**. **Hút khí thải dây chuyền sản xuất**: **10 m/s**. Là preset vận tốc theo loại hệ, chọn cho từng mạng trong dialog tính cỡ `HVACDUCTLINE`, sửa được, cạnh cấp/gió tươi/hồi/hút. Ánh xạ mã hệ (giả định, mục 3.A): `SE` → sự cố, `PE` → sản xuất (cả hai mã đã có trong `HVACNORM`); nhánh cuối "sự cố" lấy 15; R Pa/m không áp cho hai preset này (chỉ trần vận tốc). |
| Q18 | "Tính lại từ tường": dòng **chỉ đổi tên** (lựa chọn mở (a) của C3; người dùng "đồng ý đề xuất" 30/11) | Hình và loại (room / shaft) như lúc ghi, chỉ tên khác: nếu **đúng một** phòng tìm lại chứa điểm trong của dòng thì dòng được thay bằng phòng đó, **giữ id và tên người dùng** (hình, loại, nhãn, dấu X là của phòng tìm lại; bản ghi ngữ cảnh lưu tên Python nên lần tính sau dòng vẫn là "chỉ đổi tên"). Không có phòng nào, có hơn một, điểm trong cách một đường bao tìm lại dưới **100 mm** (`ReviewThresholds.CarryNameEdgeMm`: nằm trên/sát tường hay nét chia mới), hai dòng cùng trỏ một phòng, hoặc phòng đó nằm đè một dòng được giữ: **giữ dòng như cũ** và gắn cờ "name not carried to a room found again: check it" (lưu trong ngữ cảnh kèm khoá hình; cờ mất khi sửa đường bao hoặc ở lần tính lại sau). "Điểm trong" = `ReviewModel.LabelPointOf` (điểm nhãn Python khi còn nằm trong đường bao, không thì điểm trong của `InteriorPoint`); "chứa" = chẵn-lẻ trên dây cung. `set_type` / nút Room / shaft đổi **loại** (`DraftRoom.Kind`, cột "Loại" của mục 3.C), nên dòng đổi tên rồi đổi loại vẫn **giữ** như dòng đã sửa. Dòng đổi đường bao hoặc loại và dòng người dùng thêm: giữ như trước. |
| Q19 | Phòng tìm lại **chồng một phần** lên dòng được giữ (lựa chọn mở (b) của C3; 30/11) | Vẫn thêm như trước; cờ mới "overlaps room &lt;id&gt;" ở **cả hai** dòng. Cờ tính trong mô hình cho mọi cặp dòng (không chỉ sau tính lại): diện tích chung (chính xác cho đa giác đơn, kể cả lõm; cung bỏ qua) **trên 0,5 m2 và trên 2 %** phòng nhỏ hơn (`ReviewThresholds.OverlapMinM2`, `OverlapMinShare`), nên chạm cạnh, chạm góc và dải mỏng dọc tường không tính. Dòng lệnh của tính lại báo số cặp. |
| Q20 | Người dùng trả lời ngày 01/12 (không đánh số trong bản duyệt 30/11) | (1) **Mã `SE` = thông gió sự cố, `PE` = hút khí thải dây chuyền sản xuất: ĐÃ XÁC NHẬN** (hết là giả định của Q17). (2) **Cảnh báo của cửa sổ duyệt phòng chuyển sang tiếng Việt** (chuỗi hiện cho người dùng: `ReviewCore.cs` `ReviewModel.Flags`, `ReviewFlags`; định danh, tên mã và tên cột giữ tiếng Anh; test sửa theo). (3) **Chấp nhận các ngưỡng cảnh báo hiện tại** (lệch nhãn `DT.` > 15 %, ≥ 150 m2, < 2 m2, hộp KT > 6 m2, chồng > 0,5 m2 và 2 %, mang tên cách đường bao ≥ 100 mm) **và các lựa chọn còn mở của C1, C2, C3 như đã đề xuất** (mục 10, cuối từng phần; C3 (c) vùng tính lại là hộp chữ nhật quanh vùng chọn cũ, (d) chỗ bít chỉ gồm ô mở giữa hai đầu tường). |

Con số "chưa xác nhận" còn lại (bước cỡ gió, dãy cỡ tròn EN 1506 (14/12: thay bằng dãy 100…1250 bước 50 mm), "giữ chiều cao", hệ số đồng thời) vẫn là mặc định để kỹ sư duyệt.

## 10. Tiến độ

Mỗi giai đoạn ghi kết quả ở đây khi xong.

**P0 xong 30/11 (máy `Admin`, AutoCAD 2023 + ZWCAD 2026).** Code (file mới đã duyệt trong mục 3.C; `HvacReview.cs` tạm chứa lệnh thử
và bộ kiểm tự động, sẽ thành `HVACREVIEW`/`HVACREVIEWDO` ở C1):
- `cad_addin/src/ReviewHost.cs`: `IReviewHost` (`Kind`, `Visible`, `Show`, `Hide`, `Describe`), `ReviewHost.Create` chọn theo biến môi
  trường `HVACAI_REVIEW_HOST` = `palette` (mặc định), `form` (form không modal, `Application.ShowModelessDialog`), `none` (accoreconsole,
  không cửa sổ); `PaletteHost` (PaletteSet, GUID cố định để CAD nhớ vị trí, neo phải) và `FormHost`, tách bằng `NoInlining`.
- `cad_addin/src/ReviewPalette.cs`: UserControl WinForms (lưới, nút Zoom, nút chạy lệnh ẩn), `IReviewPaletteActions`; chỉ chọn dòng sau
  khi người dùng bấm/gõ phím trong lưới (lưới tự chọn dòng đầu khi hiện), không link vào project accoreconsole.
- `cad_addin/src/HvacReview.cs`: lệnh `HVACREVIEWSPIKE` (mở palette cho bản vẽ đang mở, đọc polyline kín trên `HVAC-ROOM`), `HVACREVIEWDO`
  (ẩn, chạy việc palette xếp hàng, như `HVACAIRUN`), `HVACREVIEWSPIKETEST` (chỉ trong test mode); phiên theo từng bản vẽ (sự kiện
  database chỉ đánh dấu bẩn, làm mới bằng timer 250 ms khi CAD rảnh), làm sáng bằng transient, zoom bằng `SetCurrentView`, `SetImpliedSelection`
  khi chọn dòng, theo `DocumentActivated`, nút xám khi có lệnh chạy.
- `tests/ReviewSpike/run-acad-spike.ps1` (accoreconsole, `HVACAI_REVIEW_HOST=none`) và suite `palette` của `tests/Zw/run-zw-tests.ps1` (hai
  `ZWCAD.exe` riêng: PaletteSet và form).

| Kiểm | AutoCAD 2023 | ZWCAD 2026 |
|---|---|---|
| **R1** palette hiện, neo, ẩn, hiện lại | **Chưa kiểm trong cửa sổ** (accoreconsole không có `PaletteSet`; không chạy `acad.exe`). Build sạch, API có trong `AcMgd.dll` 2023. Thử tay: T41 | **Đạt (tự động)**: PaletteSet 300x827 neo phải, lưới 5 hàng, ẩn/hiện lại; form dự phòng cũng đạt |
| **R2** rê chuột → làm sáng | Chuỗi sự kiện đạt (headless); chuột thật **thử tay** T41 | Chuỗi sự kiện đạt (gọi đúng handler `CellMouseEnter`); chuột thật **thử tay** T42 |
| **R3** transient | Thêm/xoá/regen không lỗi (headless); nhìn thấy: **thử tay** | **Đạt (tự động)**: thấy trên màn hình (ảnh chụp cửa sổ bằng `PrintWindow`: ~19 000 điểm ảnh vàng với, 4 không), còn sau regen và sau zoom đi rồi về |
| **R4** zoom bằng `SetCurrentView` ngoài lệnh, dưới `LockDocument` | **Đạt (headless)**: tâm view đúng phòng, chiều cao 14 000 | **Đạt (tự động)**, cả nhấp đôi qua handler |
| **R5** nút gọi lệnh ẩn | **Đạt (headless)**: `HVACREVIEWDO` chạy trong lệnh (CMDACTIVE > 0), một `U` hoàn tác cả bước; (accoreconsole chỉ chạy chuỗi `SendStringToExecute` sau khi script hết, nên script gọi lệnh ẩn và `U` giữa các bước) | **Đạt (tự động)**: `PerformClick` → `SendStringToExecute("_.HVACREVIEWDO ")` chạy khi rảnh; nút xám trong lúc lệnh chạy và sáng lại; một `U` hoàn tác cả bước |
| **R6** sự kiện database | **Đạt (headless)**: ghi, xoá (`ObjectErased`), `U` (`ObjectUnerased`) đều đánh dấu bẩn, danh sách làm mới | **Đạt (tự động)** như vậy, danh sách palette cập nhật; grip thật: **thử tay** (T41 bước 5) |
| **R7** chọn từ palette | `SetImpliedSelection` + `SelectImplied` đạt; grip nhìn thấy: **thử tay** | **Đạt**: chọn dòng trong palette làm phòng thành vùng chọn trước; grip nhìn thấy: **thử tay** |
| **R8** đổi / đóng bản vẽ | accoreconsole chỉ có một bản vẽ: **thử tay** | **Đạt (tự động)**: mở bản vẽ hai (`DocumentActivated`), palette theo sang (0 phòng), chuyển lại (5 phòng), đóng bản vẽ hai (`DocumentToBeDestroyed`) |
| **R9** gõ lệnh ngay sau khi bấm palette | **Thử tay** (T41 bước 7) | **Thử tay** (T42) |
| **R10** `-BOUNDARY` cho "bấm điểm trong phòng" | Làm ở C3 (xem dưới): accoreconsole **không có** lệnh BOUNDARY, chỉ kiểm được đường từ chối; thử tay T51 | Làm ở C3; kiểm trong suite `palette` (chưa chạy, máy `Admin`, T48) |

Phát hiện: (1) **Không cần `#if ZWCAD`**: cùng mã, qua phép đổi namespace, biên dịch và chạy trên ZWCAD (`PaletteSet`, `PaletteSetStyles`,
`DockSides`, `ShowModelessDialog`, `SetCurrentView`, `TransientManager`, `LockDocument`, `Open`/`CloseAndDiscard` đều có cùng tên và cùng hành vi
trong các kiểm tra). `PaletteSet` không có `Close()` (cả hai CAD): ẩn bằng `Visible = false`. (2) Một lệnh `U` trong accoreconsole hoàn tác
cả một lệnh kiểm không ghi gì nếu lệnh đó có undo marker, nên lệnh kiểm dùng `NoUndoMarker`. (3) Trong accoreconsole, method chứa trực tiếp
các lời gọi `Editor` / `DocumentManager` chỉ có trong `AcMgd` làm tiến trình sập (mã 0xC00000FD) ngay khi bắt đầu chạy method (nghi do JIT; chưa tách ra lời gọi nào là thủ phạm); gói chúng vào method `NoInlining` riêng là đủ
(giống `DialogHost`). (4) Lưới WinForms tự chọn dòng đầu khi hiện, nên chỉ nhận lựa chọn sau thao tác người dùng. (5) Đo trên ZWCAD: ảnh chụp
bằng `PrintWindow` thấy được vùng vẽ; `CopyFromScreen` chỉ thấy 4 điểm vàng cả khi có highlight (chưa rõ lý do, có thể cửa sổ của instance test không nằm trên cùng).

**Quyết định cho giai đoạn C:** giữ **PaletteSet làm mặc định** (đã chạy đúng trên ZWCAD 2026 trong mọi kiểm tự động) và **form không modal làm dự phòng**
(đã chạy đúng trên ZWCAD, đặt `HVACAI_REVIEW_HOST=form`; đổi sang mặc định chỉ là sửa một dòng trong `ReviewHost.Mode`). **Còn một điều kiện:** PaletteSet trên
AutoCAD 2023 thật chưa được thấy chạy (T41); nếu T41 thất bại ở R1, mặc định của AutoCAD chuyển sang form, phần còn lại của giai đoạn C không đổi. R2 (rê chuột khi
bản vẽ có focus) và R9 (gõ ngay sau khi bấm) quyết định giao diện chi tiết và chờ T41/T42.

Test 30/11: palette suite ZWCAD 44/44 + 44/44 (PaletteSet, form); `run-acad-spike.ps1` 23/23; smoke ZWCAD 16/16 (23 lệnh, tên không trùng, mọi lệnh
public không tham số); `run-core-tests.ps1` 92 643 qua; Python 105 qua.

**C1 xong 30/11 (máy `Admin`, AutoCAD 2023 + ZWCAD 2026).** Duyệt phòng bằng palette, đúng phạm vi C1 của mục 6 (không làm C2: `review_open` của cầu nối;
không làm C3: `bridges` từ Python, "Tính lại từ tường", "Thêm từ polyline"). Người dùng duyệt làm C1 ngay sau P0 ("đồng ý ... làm tiếp C1").

Code (file mới đã duyệt trong mục 3.C; thêm một file ngoài danh sách: `ReviewRuntimeTest.cs`):
- `ReviewCore.cs` (không CAD): `DraftRoom` (id, loại, tên, nguồn auto/user, đường bao + bulge, điểm nhãn, số `DT.` của bản vẽ), `ReviewGeometry` (diện tích có cung,
  điểm trong, tự cắt, điểm bên trong), `ReviewThresholds`, `ReviewModel` (`Sync` từ bản vẽ giữ id, `Flags`, `Plan` kiểm thao tác rồi đổi thành `ReviewEdit`, `Apply`,
  `BuildCommit`), `ReviewScript` (JSON thao tác của chế độ test). Test: `tests/RoomsCoreTests/ReviewTests.cs` (project `RoomsCoreTests`, 137 kiểm x 3 locale).
- `RoomsReview.cs`: `RoomsReviewSession` (đọc các polyline kín trên `HVAC-ROOM-DRAFT`, sự kiện database chỉ đánh dấu bẩn, làm sáng + nhãn bằng transient, zoom bằng
  `SetCurrentView`, chọn dòng → vùng chọn trước, `Apply` một `ReviewEdit`, `Commit`, `Cancel`). Không dùng kiểu cửa sổ nào, accoreconsole chạy cùng mã.
- `HvacReview.cs` (viết lại từ spike): lệnh `HVACREVIEW`, `HVACREVIEWDO` (ẩn), `HVACREVIEWTEST` (chỉ test mode); `ReviewApp` (cửa sổ, hàng đợi, timer 250 ms, theo
  `DocumentActivated`, nút xám khi có lệnh); `ReviewTestDriver` (chế độ test). Đã **bỏ** `HVACREVIEWSPIKE` và các lớp spike.
- `ReviewPalette.cs` (cột `#`, Name, Type, m2, Warnings; lọc; dòng tóm tắt; nút Zoom, Rename, Room / shaft, Delete, Refresh, Commit, Cancel), `ReviewHost.cs` (không đổi).
- `RoomsWriter.cs`: tách `AddRoom` thành `AddOutline` + `AddLabel`, thêm `WriteDrafts`, `AddDraft`, `CommitDrafts`; `RoomsCore.cs` (hằng số layer / xdata nháp, `Review` =
  palette | quick); `HvacRooms.cs` (rẽ nhánh, hỏi `[Continue/Discard]`); `RoomsSettingsForm.cs` (ô "Check the rooms with").
- Test: `tests/Scripted` có thêm `<tên>.env` (biến môi trường riêng của từng kịch bản, cả hai runner), 4 kịch bản `rooms_review`, `rooms_review_edits`, `rooms_review_cancel`,
  `rooms_review_drafts`; `rooms.env` đặt `HVACAI_ROOMS_REVIEW=quick` (đường Yes/No cũ, dump không đổi); `DrawingDump.cs` không so vùng tìm kiếm lưu trong tag nháp
  (hộp chọn crossing phụ thuộc view của từng CAD); `tests/ReviewSpike/run-acad-spike.ps1` và suite `palette` chạy `HVACREVIEWTEST` (các kiểm R1-R8 của P0 chuyển sang phiên thật,
  thêm Room/shaft, Delete, Rename, Commit, Cancel qua lệnh ẩn, `U` sau mỗi bước, `HVACREVIEW` mở lại).

Kết quả:

| Kiểm | AutoCAD 2023 | ZWCAD 2026 |
|---|---|---|
| `ReviewTests` (lõi, 3 locale) | 137 x 3 qua (tổng project `RoomsCoreTests` 696) | như vậy (cùng mã) |
| Kịch bản `rooms` (Yes/No nhanh) | qua, dump không đổi | qua |
| `rooms_review` (palette, trả lời yes, không sửa) | qua; **dump giống từng thực thể `rooms`** (13 thực thể, 0,01 mm) | qua; giống `rooms` |
| `rooms_review_edits` (đổi tên, hộp KT ↔ phòng, thêm + xoá + đổi loại đường bao, sửa hai đỉnh, Commit) | 18 kiểm qua | 18 kiểm qua, điều khiển bằng chính control của palette |
| `rooms_review_cancel` | 6 kiểm qua | 6 kiểm qua |
| `rooms_review_drafts` (nháp còn lại, Discard, Continue) | 10 kiểm qua | 10 kiểm qua, giống AutoCAD |
| `HVACREVIEWTEST` (R1-R8 + Commit / Cancel / `U` / `HVACREVIEW`) | 39 kiểm (không cửa sổ) | 62/62 (PaletteSet) và 62/62 (form) |
| Toàn bộ scripted | 192 kiểm qua (28 kịch bản) | 184 qua, 0 lỗi (28 kịch bản; KNOWN cũ của stretch_* không đổi) |
| Cầu nối (`run-replay.ps1`, suite `bridge`) | 254/254 | 301/301 |

Không cần `#if ZWCAD`: `PaletteSet`, `Hatch.AppendLoop` (transient), `DBText` transient, `SetCurrentView`, `SendStringToExecute`, sự kiện database chạy như nhau trên hai CAD
(khác biệt đã biết của ZWCAD không chạm tới đường này vì nút chỉ gửi chuỗi khi `CMDACTIVE` = 0 và không có dấu xuống dòng).

Phát hiện và lựa chọn mở (chi tiết ở `docs/COMMAND_SPECS.md`, "HVACROOMS review window"): (1) cờ "hộp KT không có dấu X" **chưa làm** (`rooms.json` không có cờ X theo phòng; C3 thêm trường
Python). (2) Ngưỡng cờ là giả định: lệch nhãn `DT.` > 15 %, ≥ 150 m2, < 2 m2, hộp KT > 6 m2. (3) Tô mờ khi làm sáng dùng hatch đặc transient bọc try/catch (nếu CAD không vẽ thì chỉ còn viền).
(4) `PipeTransients.cs` không sửa (làm sáng và nhãn nằm trong `RoomsReviewSession`). (5) Chọn trong bản vẽ → dòng sáng theo (`ImpliedSelectionChanged`) để sau, như mục 3.C cho phép.
(6) Nháp nằm trong model space. (7) Vùng tìm kiếm và chiều cao chữ lưu trong tag của mỗi nháp (không có từ điển NOD). (8) Đĩa C: của máy `Admin` gần đầy (có lúc còn 20 MB; hai file 500 MB trong `%TEMP%` có từ 27/11 không phải của test): một lần chạy accoreconsole treo tới hết 240 s vì `Copy-Item` hết chỗ (không phải lỗi mã; hồ sơ `/isolate` của accoreconsole cần ~500 MB). Các lần chạy cuối đặt `TEMP` của tiến trình PowerShell sang `D:\hvac_tmp` (không đổi cấu hình máy). Thử tay còn lại: `docs/MANUAL_TESTS.md` T41-T44.

**C2 xong 30/11 (máy `Admin`, AutoCAD 2023 + ZWCAD 2026).** Cầu nối mở cửa sổ duyệt phòng thay Yes/No, đúng mục 7 của kế hoạch (không làm C3, D...).

Hành vi (AI và người dùng thấy):
- `propose_rooms` có `review` (mặc định `true`). Python vẫn chụp vùng chọn và chạy `arch_rooms.py` ở MCP server, rồi gửi `apply_rooms` với `review: true` (`review: false` gửi đúng yêu cầu cũ, add-in giữ preview + Yes/No).
- Add-in (trong `HVACAIRUN`, một nhóm Undo): từ chối nếu nháp của lần duyệt trước còn trên `HVAC-ROOM-DRAFT` (`failed`, "A room review is still open ... Commit or Cancel"); ghi bản nháp, mở cửa sổ duyệt (palette / form; không mở được thì `window_error`, nháp vẫn còn cho `HVACREVIEW`), đăng ký `ReviewApp.Watch` rồi **trả ngay** `answer: review_open` + `review_id` (= id yêu cầu), `drafts`, `flagged_rows`, `window`, số phòng, hộp KT, diện tích và các dòng (tên theo chế độ riêng tư). Yêu cầu xong, **hàng đợi rảnh**: AI vẫn đọc được bản vẽ trong lúc người dùng duyệt.
- Kết thúc muộn, đọc bằng `cad_result(review_id)` (trạng thái cao nhất là trạng thái duyệt; `final` vẫn là kết quả `review_open`, `review` là dữ liệu của kết thúc): `review_open` (đang duyệt); `committed` {written {rooms, replaced_earlier, layer, label_layer}, left_as_drafts, undo}; `cancelled` {drafts_erased}; `abandoned` {reason: nháp bị xoá / `U` / xoá hết dòng, bản vẽ đóng, hoặc `HVACROOMS` Discard; một duyệt mới cùng bản vẽ cũng chuyển duyệt cũ sang abandoned}. Kết thúc đầu tiên thắng. Đóng cửa sổ bằng [x] không phải kết thúc. Mỗi kết thúc là một dòng `event: review_end` cùng id trong log cầu nối.
- Python nói gì với Copilot (`answer_meaning`, tiếng Việt, kèm tiếng Anh ở `review_open`): cửa sổ duyệt đã mở, bản nháp CHƯA là phòng, ĐỪNG gọi bước kế và đừng gọi lại `propose_rooms`, hỏi người dùng khi nào xong rồi gọi `cad_result(review_id)`; `committed` mới cho sang bước tải; `cancelled` / `abandoned` không tự gọi lại. Mô tả tool `propose_rooms` / `cad_result`, `INSTRUCTIONS` của MCP, prompt `hvac_assistant` (bước 6a) và `docs/AI_BRIDGE_GUIDE.md` đã sửa theo.
- Chế độ test: `HVACAI_TEST_ANSWER` / `HVACAI_TEST_REVIEW` chạy SAU khi yêu cầu đã trả `review_open` (`_Replay` / `_Serve` nên thấy `review_open` trước, `committed` ở `cad_result`); tool thử `test_review` (commit / cancel / erase) thay người dùng.

File: `BridgeCore.cs` (`BridgeReviewStates`, `BridgeQueue.SetReview` / `TryGetReview` (tối đa 16), `BridgeHub.SucceedReview` / `EndReview`, `BridgeLookup.ReviewState`, `cad_result`, `BridgeApplyRoomsArgs.Review`, sự kiện `review_end` của log, `test_review`), `BridgeHandlers.cs` (`ApplyRoomsReview`, `ReportReviewEnd`, `TestReview`), `HvacReview.cs` (`ReviewEnd`, `ReviewApp.Watch` theo từng bản vẽ / `NotifyEnd` / `PollWatched`, `ReviewTestDriver.EndNow`), `HvacRooms.cs` (`WriteDrafts`, `OpenReviewWindow`, báo Discard), `HvacAiBridge.cs` (`PollReview` trên tick). Không thêm file `.cs` nào; không `#if ZWCAD`.

Kết quả:

| Kiểm | AutoCAD 2023 | ZWCAD 2026 |
|---|---|---|
| `BridgeCoreTests` (3 locale) | 777 x 3 qua (thêm tham số `review`, trạng thái `cad_result`, kết thúc đầu tiên thắng, hàng đợi rảnh, log, loại 16, `test_review`) | cùng mã |
| Python (`discover -s tests`) | 111 qua (thêm 6: `review` mặc định, `review=False` gửi yêu cầu cũ, từ chối lần hai, bốn trạng thái, hub C# thật, mô tả tool) | |
| Cầu nối (`run-replay.ps1` / suite `bridge`) | 285/285 (254 + 31: lần chạy 5 `servereview`) | 359/359 (301 + 58: `servereview` và `live-review`, run sống qua Idle + `HVACAIRUN` + PaletteSet thật) |
| Kịch bản `bridge_rooms_review`, `_cancel`, `_edits` | qua, dump giống `rooms`, `rooms_review_cancel`, `rooms_review_edits` | qua; dump hai CAD giống nhau 0,01 mm |
| Scripted toàn bộ (31 kịch bản) | 429 qua, 0 lỗi, 18 KNOWN cũ (4 `stretch_*` x2 mặt + 6 xdata `ACAD` rỗng) | 200 qua (`-Suite all`: 1313 qua, 0 lỗi) |
| `run-e2e-real.ps1 -Run rooms_chain` | 40/40 kiểm của chính run (chuỗi chạy bằng review + Commit thử); thêm `prepare --arch-only` để không cần bản vẽ thầu (máy `Admin` không có) | |
| `run-core-tests.ps1` | 93 261 qua, 0 lỗi | |

Các bản vẽ / kịch bản cũ: `bridge_rooms`, `run-replay` "rooms" và `test_bridge` gọi `review=False` (dump `bridge_rooms` không đổi). Phát hiện: (1) Commit thay mất đường bao mà phòng được tìm từ đó, nên trong cùng bản vẽ thử `review` Commit phải làm sau cùng (xem thứ tự lần chạy 5). (2) Một lần chạy ZWCAD bị crash (0xC0000005) lúc serve khi phiên điều phối bị khởi động lại giữa chừng; chạy lại sạch 359/359. (3) Một sửa lỗi trong lúc làm: lệnh sửa checker của tôi đã cắt nhầm một kiểm (`arch_rooms ran on the snapshot`), đã khôi phục (ZWCAD 300 thay vì 301 là vì thế).

Lựa chọn còn mở: (a) `apply_rooms` ở add-in không có `review` thì là Yes/No (mặc định true nằm ở tool Python); (b) từ chối duyệt thứ hai dùng mã `failed` (không có mã riêng); (c) `window_error` thay vì thất bại khi cửa sổ không mở được; (d) `abandoned` cũng khi có duyệt mới cùng bản vẽ; (e) phát hiện "nháp đã mất" nhờ timer của cửa sổ hoặc tick của bộ điều phối cầu nối, tối đa vài trăm ms; (f) cầu nối dừng rồi Start lại thì kết thúc ghi vào hub cũ (cad_result của hub mới trả `unknown`). Thử tay còn lại: `docs/MANUAL_TESTS.md` T45-T47.

**C3 xong 30/11 (máy `PC`, AutoCAD 2021; phần ZWCAD chưa chạy, chờ máy `Admin`).** Đúng dòng C3 của mục 6 ("`bridges` từ Python, vẽ chỗ bít,
'Tính lại từ tường', 'Thêm từ polyline'") cùng hai việc mục 3.C / mục 4 giao cho C3: cờ "hộp KT không có dấu X" (C1 để lại) và R10 (`-BOUNDARY` cho
"bấm điểm trong phòng"). Không làm D, A, B; không thêm file `.cs` nào của add-in (chỉ thêm file test `tests/RoomsCoreTests/ReviewC3Tests.cs`); không `#if ZWCAD`.

Hành vi:
- **Python** (`arch_rooms.py`): `rooms.json` có thêm `bridges` (các ô mở đã bít giữa hai đầu tường đối diện, `[x1,y1,x2,y2]`, dài trước, tối đa 500;
  các chỗ nối khe 50 mm **không** liệt kê, vẫn đếm trong `stats.bridges`; `stats.openings` = số đã liệt kê) và `x_mark` theo phòng (có dấu X hai
  đường chéo bên trong). Hai trường đều tuỳ chọn: C# đọc được kết quả cũ.
- **Ngữ cảnh duyệt trong bản vẽ:** cùng nhóm Undo với bản nháp, `HVACROOMS` (và `apply_rooms` của cầu nối khi `review`) ghi **một xrecord**
  `HVACAI_ROOMREVIEW` trong từ điển NOD: layer tường + ngưỡng của lần chạy (cầu nối đọc từ `request_rooms.json` mà `propose_rooms` ghi trong thư mục
  snapshot), các `bridges`, và từng nháp như lúc ghi (handle, id, loại, tên, khoá hình `ShapeKey`, dấu X). Commit hết nháp hoặc Cancel thì xoá nó (U trả
  lại). Không nằm trong model space nên dump scripted không đổi; tag nháp không đổi (C1 ghi "không có từ điển NOD": C3 đổi lựa chọn đó vì danh sách
  layer tường và 500 đoạn bít không vừa xdata một polyline).
- **Cờ** "shaft without an X mark: check it" cho hộp KT mà Python biết là không có X (nhận ra nhờ chữ HKT/gen/shaft hoặc kích thước); không biết (người
  dùng vẽ, lần chạy cũ) thì không cờ.
- **Chỗ đã bít** vẽ bằng transient **đỏ nét đứt** (ba đoạn LINE mỗi chỗ: transient không dựa được vào linetype đã nạp) khi cửa sổ hiện và ô "Show closed
  openings" được đánh dấu (mặc định có).
- **"Recompute from walls"** (nút; thao tác test `recompute`): các đối tượng model space có extents chạm vùng đã tìm (vùng trong tag nháp; không có thì hộp
  quanh các nháp + 1 m), trừ layer tắt/đóng băng và layer của chính lệnh (phòng, nhãn, nháp; `HVAC-ROOM-SPLIT` vẫn lấy), được chụp lại và Python chạy lại
  với layer tường + ngưỡng của ngữ cảnh. **Giữ** dòng `source=user`, dòng không có bản ghi trong ngữ cảnh (bản sao, polyline người dùng vẽ) và dòng đã đổi
  đường bao, **tên hoặc loại** (đúng "phòng người dùng đã sửa/thêm"; muốn chương trình tìm lại dòng đã sửa thì xoá dòng đó trước); các dòng còn lại bị xoá và
  thay bằng kết quả mới, trừ phòng mới nằm đè dòng được giữ (một điểm trong của bên này nằm trong bên kia). Id của Python giữ nguyên nếu không trùng dòng được
  giữ, còn lại lấy `R<n>` trống đầu tiên. Một giao dịch, một nhóm Undo (lệnh ẩn `HVACREVIEWDO`).
- **"Add room..."** (nút; mục "Thêm từ polyline" của mục 3.C cộng R10): `Pick a point inside the room to add or [Polyline] <done>:`. Điểm: chạy `-BOUNDARY`
  của chính CAD qua `Editor.Command` (tập biên = những gì trên màn hình, có đảo), polyline kín chứa điểm thành nháp của người dùng, mọi thứ `-BOUNDARY` tạo
  ra bị xoá; điểm nằm trong một dòng có sẵn bị từ chối. `Polyline`: chép một LWPOLYLINE kín (Closed hoặc đỉnh đầu lặp lại) ở layer bất kỳ trừ layer nháp,
  giữ cung; polyline gốc giữ nguyên. Thao tác test: `add_boundary` / `add_from_polyline` {x, y} (polyline kín nhỏ nhất quanh điểm), `draw_split` (thay cho nét
  người dùng vẽ trên `HVAC-ROOM-SPLIT`).

File: `arch_rooms.py`; `RoomsCore.cs` (`RoomItem.XMark`, `RoomsResult.Bridges`, `ReviewContextKey`, `ParseRequest`, `ResolvePaths`); `ReviewCore.cs`
(`DraftRoom.XMark`, `ReviewGeometry.ShapeKey`, `ReviewFlags`, bốn loại sửa mới, `ReviewContext`, `ReviewOriginal`, `RecomputePlan`, `ReviewMerge`);
`RoomsWriter.cs` (`WriteDrafts` có ngữ cảnh và danh sách xoá, `ReadContext` / `WriteContext` / `RemoveContext`, `AddDraft` có cung); `RoomsReview.cs` (đọc
ngữ cảnh, chỗ bít, `AddFromBoundary`, `AddFromPolyline`, `AddInteractive`, `Recompute`, xoá ngữ cảnh khi Commit/Cancel); `HvacReview.cs` (nút mới, chỗ bít,
driver bấm nút Recompute thật); `ReviewPalette.cs` (nút "Add room...", "Recompute from walls", ô "Show closed openings"); `HvacRooms.cs` (ghi ngữ cảnh,
`ResolvePython`, `ObjectsInRegion`); `RoomsSettingsForm.cs` (dùng `ResolvePaths`); `BridgeHandlers.cs` (đọc `request_rooms.json`); `ReviewRuntimeTest.cs`
(bước C3). Test: `tests/test_arch_rooms.py` (+4), `tests/RoomsCoreTests/ReviewC3Tests.cs` (133 kiểm x 3 locale), kịch bản `rooms_review_walls`, bước C3 của
`HVACREVIEWTEST`.

Kết quả (máy `PC`, AutoCAD 2021; nền trước khi sửa: core 93 261, Python 111, scripted 208/31 kịch bản, spike 39, replay 285, `rooms_chain` 40/40, đều qua):

| Kiểm | AutoCAD 2021 | ZWCAD 2026 |
|---|---|---|
| `run-core-tests.ps1` | 93 660 qua (`RoomsCoreTests` 696 → 1 095) | cùng mã |
| Python (`discover -s tests`) | 115 qua (+4: `bridges`, giới hạn 500, `x_mark`, hộp KT theo chữ không có X) | |
| Scripted (32 kịch bản) | 228 qua, 0 lỗi; `rooms_review_walls` 20/20 (đổi tên R3, nét chia, Recompute: R3 giữ, phòng phải thành 14,4 + 15 m2, hai hộp KT tìm lại, U1 từ polyline 4 m2, Commit); 36 dump cũ **giống từng byte** trước khi sửa (chỉ file trả lời của cầu nối khác ở pid/id/đường dẫn và trường mới `openings`) | **chưa chạy** (máy `Admin`: `-Suite scripted`, rồi so dump bằng `-ZwDump`) |
| `HVACREVIEWTEST` (`run-acad-spike.ps1 -Acc` 2021) | 51/51 (39 + 12: ngữ cảnh đọc lại, cờ X, vẽ/ẩn chỗ bít, thêm từ polyline, `-BOUNDARY` không có → từ chối không ghi, Commit xoá ngữ cảnh, U trả lại) | **chưa chạy** (suite `palette`: có thêm kiểm `-BOUNDARY` thật vẽ hộp 0,25 m2, U, ô "Show closed openings") |
| Cầu nối `run-replay.ps1 -AcadDir` 2021 | 285/285 | **chưa chạy** (suite `bridge`, hồi quy) |
| `run-e2e-real.ps1 -Run rooms_chain` | 40/40 kiểm của run (tổng 47 qua, 14 "lỗi" là các run khác không được yêu cầu, như nền) | |

Phát hiện: (1) **accoreconsole không có lệnh BOUNDARY**: `-BOUNDARY` kết thúc ngay, điểm gõ sau đó thành "Unknown command" (thử trên bản vẽ trắng, AutoCAD
2021). Vì vậy kịch bản scripted không dùng `add_boundary` và spike chỉ kiểm đường từ chối; R10 thật kiểm ở suite `palette` của ZWCAD và tay (T51). (2) Khi
`-BOUNDARY` thiếu hoặc không tìm thấy biên, không có gì được ghi. (3) `Editor.TraceBoundary` không dùng: chưa kiểm được có trong ZWCAD (máy `PC` không có ZWCAD).

Lựa chọn còn mở: (a) ~~dòng chỉ đổi tên/loại cũng được giữ khi tính lại~~ **quyết định 30/11 (Q18, bổ sung bên dưới): dòng chỉ đổi tên mang tên sang
phòng tìm lại; đổi loại vẫn giữ**; (b) phòng mới chồng một phần lên dòng được giữ mà không chứa điểm trong của nhau thì vẫn được thêm **và (Q19, 30/11)
cả hai dòng có cờ "overlaps room"**; (c) vùng tính lại là hộp chữ nhật quanh vùng chọn cũ (với cầu
nối là hộp của snapshot), có thể lấy nhiều đối tượng hơn lần chọn đầu; (d) chỗ bít chỉ gồm ô mở giữa hai đầu tường, không gồm dây cung cửa và chỗ nối khe 50 mm.
Thử tay: `docs/MANUAL_TESTS.md` T48 (ZWCAD, máy `Admin`), T49-T51. Giai đoạn kế theo mục 6 và Q14: **D1** (`LoadCore.Classify` + `w_per_m2_override`,
`HVACLOADUNITS` với palette).

**Bổ sung C3, 30/11 (máy `PC`, AutoCAD 2021): hai lựa chọn mở (a), (b) theo quyết định của người dùng ("đồng ý đề xuất"), xem Q18, Q19 ở mục 9.** Không thêm
file `.cs` của add-in, không API CAD mới, không `#if ZWCAD`.
- `ReviewCore.cs`: `ReviewGeometry.DistanceToOutline`, `OverlapMm2` (diện tích chung chính xác của hai đa giác đơn: phần biên của mỗi bên nằm trong bên kia,
  cạnh chung cùng chiều tính một lần, ngược chiều là chạm, không tính; dời gốc để toạ độ cỡ triệu giữ độ chính xác), `SignificantOverlap`;
  `ReviewThresholds.OverlapMinM2` 0,5, `OverlapMinShare` 0,02, `CarryNameEdgeMm` 100; `ReviewFlags.NameNotCarried`, `OverlapsPrefix`; `ReviewModel.FlagsOf` /
  `FlagTextOf` (cờ của từng dòng + cờ cần các dòng khác hoặc ngữ cảnh; cặp chồng tính lại sau mỗi `Sync` / `Apply`); `ReviewContext.RenamedOnly`,
  `NameNotCarried` (handle → khoá hình, ghi sau các bản gốc **chỉ khi có**, nên ngữ cảnh không có nó giống hệt C3 và trình đọc C3 bỏ qua nó), `AddOriginal`
  với tên Python; `ReviewMerge.Plan` (thêm `Carried`, `NotCarried`, `PartlyOverlapping`, `ToWrite`), `ReviewMerge.CarryTarget`.
- `RoomsReview.cs`: cửa sổ, nhãn transient và `flagged_rows` của cầu nối (`BridgeHandlers.cs`) dùng `FlagsOf`; `Recompute` xoá cả dòng được mang tên, ghi
  phòng tìm lại mang id + tên người dùng, lưu danh sách tên không mang được; `RoomsWriter.WriteDrafts` có tham số tuỳ chọn `foundNames`.
- Test: `ReviewC3Tests.cs` +76 kiểm mỗi locale (diện tích chung: trùng, nửa, chạm cạnh/góc, trong nhau, chữ thập, chữ L, toạ độ lớn; ngưỡng; cờ cả hai dòng,
  chạm không cờ, cập nhật sau xoá/sửa đỉnh; mang tên sang phòng trùng / sang nửa chứa điểm trong (id của nửa kia đánh lại) / theo điểm nhãn / hộp KT; không
  mang: điểm cách nét chia 50 mm (110 mm thì mang), không phòng nào, hai dòng một phòng, phòng đè dòng người dùng, đổi loại, đổi hình; cờ mất khi sửa đường
  bao; ngữ cảnh). Kiểm `Merge` cũ đổi theo: R3 nay được mang tên thay vì giữ. Kịch bản mới `rooms_review_carry` (cùng mặt bằng: đổi tên R3, R4, nét chia
  x = 6000, Recompute, Commit: R3 "Phòng A" 29,4, R4 "Phòng B" 24, R5 mới 5,4 m2; trước quyết định R4 bị giữ nguyên 29,4).

| Kiểm (AutoCAD 2021) | Kết quả |
|---|---|
| Build `HvacAiCadAddin.csproj` (`AcadDir` 2021) | 0 lỗi, 0 cảnh báo |
| `run-core-tests.ps1` | 93 888 qua (`RoomsCoreTests` 1 095 → 1 323) |
| Python | 115 qua |
| Scripted (33 kịch bản) | 245 qua (228 + 17 của `rooms_review_carry`); 33 dump cũ **giống từng byte** với lần chạy C3; dump `rooms_review_walls` khác đúng một dòng: đường bao R3 nay là đường bao tìm lại (cùng hộp 4,9 x 6 m, đỉnh đầu khác), mọi kiểm vẫn qua |
| `HVACREVIEWTEST` (`run-acad-spike.ps1 -Acc` 2021) | 51/51 |
| Cầu nối `run-replay.ps1 -AcadDir` 2021 | 285/285 |

ZWCAD chưa chạy (máy `Admin`, T48 bước 3: thêm `rooms_review_carry`).

**D1 xong 01/12 (máy `Admin`, AutoCAD 2023 và ZWCAD 2026; làm tiếp từ bản dở `ceb3c68`).** Đúng dòng D1 của mục 6 và mục 3.D: `HVACLOADUNITS` với một palette một bảng theo phòng. Không thêm file `.cs`
ngoài danh sách của kế hoạch (`HvacLoadUnits.cs` mới; `LoadUnitsReview.cs` và `LoadUnitsCore.cs` đã có từ bản dở). `HVACLOAD` và `HVACPLACEUNITS` không đổi hành vi: dump của `load`, `units`,
`bridge_loads`, `bridge_units` giữ nguyên.

Soát bản dở: nó **biên dịch được ngay** (0 lỗi, 0 cảnh báo, AutoCAD 2023), logic đúng với mục 3.D; chỗ thiếu là điểm vào lệnh, test và tài liệu. Sửa/bổ sung:
- `HvacLoadUnits.cs`: lệnh `HVACLOADUNITS` (môi trường python + bảng, hỏi `[Continue review/Discard and select again]` khi còn nháp, chọn phòng bằng pickfirst hoặc gõ `All`,
  `LoadUnitsOperation.Begin`, mở cửa sổ, bộ điều khiển test). Nháp mồ côi (dàn nháp mất phòng) bị xoá.
- `LoadUnitsCore.cs`: model có **ghim model nhưng không ghim số**: số dàn là số model đó cần (tối đa số dàn mỗi phòng của cài đặt); bản dở giữ số của model lớn nhất nên báo "nhỏ hơn tải" oan.
  Cảnh báo từng dòng chuyển sang tiếng Việt (quyết định 01/12, Q20).
- `LoadUnitsReview.cs`: tách `LoadUnitsOperation.WriteDrafts` (phần không cần Python) khỏi `Begin` cho kiểm runtime; `LoadUnitsApp.RefreshIfDirty(force)` và `WindowVisible`.
- "Hỏi trước khi đặt lại dàn người dùng đã dời" (mục 3.D bước 4) làm **không bằng câu hỏi**: dàn bị dời/xoay (so với toạ độ trong tag nháp) không bao giờ bị đặt lại bởi một lần sửa; model đổi thì
  thay block tại chỗ, số dàn đổi thì giữ nguyên và dòng báo "dàn khác với lựa chọn: bấm Reset units"; nút `Reset units` là quyết định của người dùng (chi tiết ở `AGENTS.md`).
- Test: `tests/LoadCoreTests` link `LoadUnitsCore.cs` + `UnitPlacementCore.cs`; `LoadUnitsTests.cs` (359 kiểm mỗi locale: `Classify` so với `classify_vectors.json` cùng vector Python, `RoomLoad`
  với `w_per_m2_override`, mô hình, mọi sửa và từ chối, hành động `UnitAction`, cảnh báo, tag, script test); `compare.py` thêm `xdata_without`; kịch bản scripted `load_then_units` (nền: `HVACLOAD` rồi
  `HVACPLACEUNITS`), `loadunits` (Commit không sửa, dump **giống từng entity** `load_then_units`), `loadunits_edits` (safety, loại, W/m2, dàn bị dời, ghim model + số, bỏ qua phòng, commit),
  `loadunits_keep` (dàn bị dời giữ nguyên khi số dàn đổi), `loadunits_cancel`, `loadunits_drafts` (Discard / Continue); `HVACREVIEWTEST` thêm bước D1 (21 kiểm: dòng, tóm tắt, rê/chọn làm sáng phòng **và** dàn,
  pickfirst, zoom, sửa ô qua lệnh ẩn, `U`, Cancel).

| Kiểm | AutoCAD 2023 | ZWCAD 2026 |
|---|---|---|
| Build (`HvacAiCadAddin.csproj` x64; bản Zw vào thư mục tạm của runner) | 0 lỗi, 0 cảnh báo | 0 lỗi, 0 cảnh báo |
| `run-core-tests.ps1` | 94 797 qua (`LoadCoreTests` 1 077 = 3 x 359; `RoomsCoreTests` 1 323) | cùng mã |
| Python (`discover -s tests`) | 120 qua (+5 của `w_per_m2_override` / `classify`) | |
| Scripted (39 kịch bản) | 286 qua, 0 lỗi (33 kịch bản cũ + 6 mới; 245 → 286) | 278 qua + 8 KNOWN (bốn `stretch_*`, như trước), 0 lỗi |
| So dump hai CAD (`-ZwDump`, `run-acad-scripted.ps1`) | 587 qua, 0 lỗi, 24 KNOWN (bốn `stretch_*`; nhãn MTEXT có thêm xdata `ACAD` rỗng trên ZWCAD, giờ cả sáu kịch bản D1 nằm trong `known-failures.json`); dump `loadunits` = `load_then_units` trên cả hai CAD | |
| `HVACREVIEWTEST` (`run-acad-spike.ps1`; `-Suite palette` của ZWCAD) | 72/72 (51 + 21 của D1) | palette thật 109/109 và form 109/109 (62 + 26 của C3 + 21 của D1) |
| Cầu nối `run-replay.ps1 -AcadDir` 2023 / suite `bridge` | 285/285 | 359/359 |
| `run-zw-tests.ps1 -Suite all` | | smoke 16, duct 516, unit 28, oduriser 33, norm 37, scripted 278, bridge 359, palette 109, palette-form 109: **1 485 qua, 0 lỗi** |

**T48 (phần ZWCAD của C3) xong 01/12:** build Zw sạch; suite `palette` (PaletteSet thật và form) qua mọi kiểm "C3 ...", kể cả **`-BOUNDARY` thật** (hộp 0,5 x 0,5 m thành dòng `U2` 0,25 m2, không để lại gì khác, `U`
hoàn tác, Commit xoá ngữ cảnh, `U` trả lại); kịch bản `rooms_review_walls` và `rooms_review_carry` qua trên ZWCAD (bấm "Recompute from walls" thật); không cần sửa mã (`Editor.Command("_.-BOUNDARY")`, `Xrecord`, `DBDictionary`
chạy như AutoCAD). D1 chạy trên palette thật và form của ZWCAD lần đầu: mọi kiểm qua ngay.

Lựa chọn còn mở của D1 (chi tiết ở `docs/COMMAND_SPECS.md`): (a) phòng bị bỏ qua không bị ghi và cũng không bị xoá gì (tải cũ, nhãn cũ ở nguyên); (b) chưa có nút xoay/đặt lại hàng loạt ngoài `Reset units`; (c) Commit không in cảnh báo ở dòng lệnh về
phòng giữ dàn đã dời khác với lựa chọn (cửa sổ có cờ); (d) hai đường bao cùng id là hai dòng; (e) chưa có cầu nối cho D (D2). Thử tay: `docs/MANUAL_TESTS.md` T52-T54. Giai đoạn kế theo mục 6: **D2** (cầu nối `propose_load_units`), rồi A1/A2, B1/B2.

**D2 xong 01/12 (máy `Admin`, AutoCAD 2023 và ZWCAD 2026).** Đúng dòng D2 của mục 6 và mục 7: cầu nối cho `HVACLOADUNITS`, như C2 đã làm cho phòng. Không thêm file `.cs`; không `#if ZWCAD`. `propose_loads`, `propose_units`,
`propose_routes`, `propose_ductline` không đổi (mục 7).

Hành vi (AI và người dùng thấy):
- Tool MCP mới `propose_load_units` (22 tool) trên vùng chọn là các đường bao `HVAC-ROOM`; tham số tuỳ chọn `safety_factor` (0,5-3), `max_kw`, `max_units`, `clearance`, `tolerance_pct` (giá trị nhớ của `HVACLOAD` / `HVACPLACEUNITS` khi bỏ trống; không lưu), `review`
  (mặc định `true`). Không có bước Python ở MCP server: add-in chạy `heat_load.py` như lệnh `HVACLOADUNITS` (tool cùng tên ở add-in, nhận pickfirst).
- Add-in (trong `HVACAIRUN`, một nhóm Undo): từ chối nếu còn nháp của lần duyệt trước (`failed`, "A loads and units review is still open ... Commit or Cancel"), `nothing_selected` khi chưa chọn gì, `nothing_to_do` khi vùng chọn không có đường bao phòng;
  `LoadUnitsOperation.Begin` ghi tải nháp (tag `HVACAI_LOADDRAFT`) và dàn nháp (`HVACAI_UNITDRAFT`), mở cửa sổ (`OpenWindow`; không mở được thì `window_error`), đăng ký `LoadUnitsApp.Watch` rồi **trả ngay** `answer: review_open` + `review_id`, `kind: load_units`,
  `rooms`, `cooled`, `drafts` (số dàn nháp), `total_kw`, `safety_factor`, `flagged_rows`, `table_is_placeholder: true`, `window`, các dòng phòng (loại, W/m2, kW, model, số dàn, cờ; tên theo chế độ riêng tư) và lời nhắc; hàng đợi rảnh.
- Kết thúc muộn đọc bằng `cad_result(review_id)` (cùng cơ chế C2: kết thúc đầu tiên thắng, sự kiện `review_end` trong log): `committed` {written {rooms, units, replaced_earlier, total_kw, skipped_rooms, unit_layer, csv_file}, undo}; `cancelled` {drafts_erased};
  `abandoned` {reason: nháp bị xoá / `U`, bản vẽ đóng, `HVACLOADUNITS` Discard, một duyệt mới}. [x] không phải kết thúc.
- `review=false` **bị từ chối ở phía Python** ("propose_load_units luôn mở cửa sổ duyệt ... dùng propose_loads rồi propose_units"): tool mới không có đường Yes/No cũ, đường đó chính là hai tool giữ nguyên.
- Python nói gì với Copilot (`answer_meaning`, tiếng Việt kèm tiếng Anh ở `review_open`): cửa sổ duyệt TẢI VÀ DÀN LẠNH đang mở, tải và dàn là bản nháp, W/m2 là GIÁ TRỊ TẠM, ĐỪNG gọi `propose_routes` hay gọi lại, hỏi người dùng rồi `cad_result`; `committed` mới cho sang `propose_routes`.
  `cad_result` chọn lời theo tool của `id` (hoặc `kind` do add-in báo). `INSTRUCTIONS` của MCP, mô tả tool, prompt `hvac_assistant` (bước 6 b+c) và `docs/AI_BRIDGE_GUIDE.md` đã sửa theo.
- Chế độ test: `HVACAI_TEST_ANSWER` / `HVACAI_TEST_REVIEW` chạy SAU khi yêu cầu đã trả `review_open` (`LoadUnitsTestDriver`); tool thử `test_review` có tham số `kind: load_units` (commit / cancel qua nút của cửa sổ, erase xoá nháp để thành `abandoned`).

File: `BridgeCore.cs` (`ProposeLoadUnits`, `BridgeLoadUnitsArgs`, `CheckLoadUnits`, `kind` của `test_review`), `BridgeHandlers.cs` (`ProposeLoadUnits`, `ReportLoadUnitsEnd`, `TestLoadUnitsReview`), `LoadUnitsReview.cs` (`LoadUnitsApp.Watch` / `NotifyEnd` / `PollWatched`,
`OpenWindow`, `LoadUnitsTestDriver.EndNow`, `CommitResult` thêm `Skipped`, `Csv`), `HvacReview.cs` (`ReviewEnd` thêm trường D2), `HvacLoadUnits.cs` (Discard báo `abandoned`), `HvacAiBridge.cs` (điều phối, `PollReview` cả hai cửa sổ); Python `aitools/cad_tools.py`, `mcp_server.py`.

Kết quả (chạy mốc D2):

| Kiểm | AutoCAD 2023 | ZWCAD 2026 |
|---|---|---|
| `run-core-tests.ps1` | 94 860 qua, 0 lỗi (`BridgeCoreTests` 798 x 3: +21 mỗi locale) | cùng mã |
| Python (`discover -s tests`) | 125 qua (+5: `propose_load_units` trả ngay, tham số, `review=false`, từ chối, `cad_result` bốn trạng thái) | |
| Scripted (42 kịch bản, ba mới `bridge_loadunits`, `_cancel`, `_edits`) | 625 qua, 0 lỗi, 27 KNOWN khi so dump hai CAD (`-ZwDump`; bốn `stretch_*` và xdata `ACAD` rỗng của nhãn MTEXT, thêm ba kịch bản mới) | 297 qua + 8 KNOWN (bốn `stretch_*`), 0 lỗi |
| Cầu nối (`run-replay.ps1 -AcadDir` 2023 / suite `bridge`) | 324/324 (285 + 39: lần chạy 6 `serveloadunits`, hai yêu cầu của `requests_empty`) | 398/398 (359 + 39) |
| `HVACREVIEWTEST` (`run-acad-spike.ps1`; `-Suite palette`) | 72/72 | palette thật 109/109 và form 109/109 |
| `run-zw-tests.ps1 -Suite all` | | smoke 16, duct 516, unit 28, oduriser 33, norm 37, scripted 297, bridge 398, palette 109, palette-form 109: **1 543 qua, 0 lỗi** |

Khác biệt ZWCAD: không có (cùng mã, cùng kết quả; dump `bridge_loadunits*` hai CAD giống nhau trừ xdata `ACAD` rỗng của nhãn MTEXT, đã nằm trong `known-failures.json` như sáu kịch bản D1).

Lựa chọn còn mở của D2: (a) `propose_load_units` không có bước Python ở MCP server (add-in chạy `heat_load.py`), nên không có `type_overrides` / `w_per_m2` theo lần gọi: người dùng sửa trong cửa sổ (đúng tinh thần mục 7 "AI không nhìn thấy bảng");
(b) `review=false` bị từ chối thay vì chạy luồng Yes/No (hai tool cũ là luồng đó); (c) từ chối duyệt thứ hai dùng mã `failed`, như C2; (d) hai duyệt (phòng và tải) có thể mở cùng lúc, mỗi cái có watch riêng; (e) kết thúc `committed` cả khi mọi phòng bị bỏ qua (`written.rooms` = 0, `skipped_rooms` = N);
(f) bản vẽ của lần chạy 6 dùng thêm một đường bao `R9` trên `HVAC-ROOM` (đường bao `R1` của bộ setup nằm trên `BRIDGE-TEST` nên add-in không coi là phòng). Thử tay: `docs/MANUAL_TESTS.md` T55, T56. Giai đoạn kế theo mục 6: A1/A2, B1/B2 (E sau).

**A1 xong 01/12 (máy `Admin`, chỉ lõi, không đụng lệnh nào).** File mới (đã duyệt ở mục 3.A), không phụ thuộc AutoCAD:
- `cad_addin/src/FluidMathCore.cs` (namespace `HvacAiCadAddin.Sizing`, dùng chung với B): `FluidProps` (`Air` ρ 1,2 / ν 1,5e-5 / ε 0,09 mm; `Water` ρ 999,7 / ν 1,307e-6 / ε 0,045 mm), `FluidMath.FrictionFactor` (Colebrook lặp, tầng 64/Re), `EquivalentDiameter` (Huebscher), `PressureGradient(Q, D, fluid)` (Darcy, vận tốc của hình tròn tương đương như mục 3.A), `RectPressureGradient`.
- `FlowTreeCore.cs` (cùng namespace, dùng chung với B): `FlowTree.Build(nodeCount, edges, root)` (BFS; `Loops`, `Unreached`), `SetDemand`, `Accumulate(mainShare)` (lưu lượng cộng dồn, `MissingLeaves`, vai trò `Main`/`Branch`/`End`).
- `DuctSizingCore.cs` (namespace `HvacAiCadAddin.Ducts`): `DuctSizingSettings` (preset `Supply` / `Return` / `Emergency` / `Process`, `PresetForSystem` SA OA MA PA / RA EA TA KE / SE / PE, trần v, R, `UseFriction`, `MinSize` 150, `MaxHeight`, `MaxWidth`, `AspectWarn` 4, `KeepHeight`, `Round`), `DuctSizer.SizeTree(tree, settings)` (lá về gốc, diện tích không nhỏ đi về gốc; rồi gốc về lá để giữ chiều cao), `SizeRect`, `SizeRound` (dãy EN 1506; từ 14/12 dãy 100…1250 bước 50 mm), `DuctSizeResult` (cỡ, v, Pa/m, cờ `AspectOver`, `HeightAtLimit`, `NoFit`, `VelocityOver`, `FrictionOver`, `NoFlow`).
- Test: `tests/DuctCoreTests/DuctSizingTests.cs` (link ba file; 1000 L/s trong 500x400 ra v 5,00 / De 488,1 / f 0,01734 / 0,609 Pa/m; nước DN100 ra v 1,01 m/s / 0,02076 / ≈104 Pa/m; Colebrook thoả phương trình; cỡ theo preset so với tìm vét cạn; SE 1000 L/s = 250x200, PE 800 L/s = 400x200; chiều cao tối đa không bao giờ bị vượt, tỷ lệ > 4 chỉ gắn cờ và đổi `AspectWarn` không đổi cỡ; cây dòng chảy). `run-core-tests.ps1 -Only Duct`: 4443 qua, 0 lỗi; hai bản build (AutoCAD, ZWCAD) 0 lỗi 0 cảnh báo.
- Lựa chọn còn mở của A1: (a) trong nhóm cỡ có diện tích trong 3 % so với nhỏ nhất, chọn tỷ lệ cạnh gần 2:1; cỡ có tỷ lệ ≤ 4 được ưu tiên trước (chỉ khi không còn cỡ nào mới chọn trong số tỷ lệ > 4 và gắn cờ); (b) chiều rộng luôn ≥ chiều cao (không có ống đứng); (c) "giữ chiều cao" nhận H của đoạn phía gốc khi W vẫn đạt, diện tích không lớn hơn đoạn phía gốc và tối đa 1,15 lần cỡ tự do (`KeepHeightAreaSlack`, giá trị tự đặt), không nhận nếu thêm cờ tỷ lệ; (d) vai trò: đoạn có lưu lượng ≥ 50 % gốc là chính, kể cả đoạn lá; (e) lá chưa có số liệu tính 0 và gắn `NoFlow`, cỡ 150x150; (f) vận tốc của cột Pa/m là của hình tròn tương đương (như mục 3.A), còn vận tốc hiện và trần là vận tốc thật Q/(W·H); (g) khi không vừa giới hạn chiều cao/rộng: trả cỡ lớn nhất cho phép với cờ `NoFit`. Giai đoạn kế: A2.

**A2 xong 01/12 (máy `Admin`, AutoCAD 2023 và ZWCAD 2026).** Đúng dòng A2 của mục 6; không đụng `HVACDUCT`, không có tool cầu nối (E để sau), `propose_ductline` vẫn theo tag. File mới (đã duyệt ở mục 3.A): `TerminalReader.cs` (đọc CMH trong tên block, chữ trong định nghĩa block, attribute, rồi TEXT/MTEXT gần đầu lá), `DuctSizingSettingsForm.cs` (preset theo hệ, giới hạn, nhãn; `DuctSizingStore` = `HVACDUCTSIZE.settings`), `DuctSizingUi.cs` (`DuctSizingForm` bảng + `DuctSizingSession`). Phần không cần AutoCAD nằm trong file A1/A2 sẵn có: `FlowText` (`FlowTreeCore.cs`: CMH, m3/h, L/s, LPM, kW), `DuctSizingOptions`, `DuctNetworkSizing`, `DuctSizer.Evaluate` (`DuctSizingCore.cs`), `DuctLineNetwork` / `BuildNetwork` / `Layout` (`DuctLineCore.cs`: `Plan` = `BuildNetwork` + `Layout`, kết quả y hệt cũ; cỡ đặt bằng `SetSize` thay `Edge.Size`).
- Dialog `HVACDUCTLINE` có ô "Duct sizes from": tag `HVACNORM` (như cũ) / một cỡ cố định (bỏ tag) / **tính từ lưu lượng**. Chế độ tính: dialog thiết lập (preset Cấp / Hồi / Sự cố / Sản xuất theo mã hệ trong tag; sửa được trần v chính-nhánh-cuối, R, "equal friction", cỡ nhỏ nhất, chiều cao / rộng tối đa, ngưỡng tỷ lệ cạnh, giữ chiều cao, tròn, lưu lượng điền cho miệng gió chưa có số, co theo quạt, ghi `HVACAI_FLOW`, nhãn và chiều cao chữ) rồi bảng: trái các miệng gió T1.. (Source, Flow CMH sửa được, gõ `250 L/s` cũng được, nút Fill điền hàng loạt chỗ trống), phải các đoạn S1.. (Role, Flow, Auto size, Size gõ tay `500x400` / `D300` có dấu ✎, v, Pa/m, Warning), dòng quạt (số đọc được và lệch %), Settings..., Recalculate, Apply, Cancel. Preview transient làm sáng hàng đang chọn. Apply thay `Edge.Size`, rồi preview xanh/cyan/đỏ và Yes/No như cũ.
- Ghi: xdata `HVACAI_FLOW` [1040 m3/h][1040 Pa/m][1040 m/s] trên block ống thẳng; nhãn MText `500x400 / 3600 CMH` trên `EIA_1 Airflow+velocity` (mặc định tắt, mỗi đoạn một nhãn, chữ 150 mm).
- Test: `tests/DuctCoreTests/DuctNetworkSizingTests.cs` (166 kiểm x 3 locale; `run-core-tests.ps1 -Only Duct`: 4941 qua, 0 lỗi): đọc chữ (CMH, m3/h, L/s x3,6, LPM, kW, dấu phẩy nghìn/thập phân, mã MTEXT, "1200CMHx" không phải đơn vị, LPM không là lưu lượng gió), nhập tay, điền hàng loạt, ánh xạ cây -> đoạn (lưu lượng cộng dồn, vai trò, trần v và R, không nhỏ đi về quạt, cỡ tay: v = Q/(WxH) tính tay, cờ vượt trần), lệch quạt (-16,67 %), co theo quạt (x1,2), thiếu số (cờ, 150x150), `Layout` = `Plan`, `SetSize` thắng tag, tuỳ chọn và `mode=`. Kịch bản `ductline_sized` (+ `ductline_sized.env`, thư mục `ductline_sized.settings`): bốn đường, miệng gió có block `Supply Hepa_610x610` (1200CMH), chữ `1800 CMH`, chỗ trống điền 500; quạt `Fan 4500CMH`; cỡ ra 600x300 / 500x300 / 450x300 / 400x300 / 250x200, đối chiếu với tìm vét cạn Colebrook + Huebscher viết riêng (đạt trần và R, diện tích trong 15 % của nhỏ nhất). AutoCAD 2023: 34 kiểm qua cùng `ductline` và `bridge_ductline`, **dump của hai kịch bản cũ trùng từng byte với HEAD trước A2**; ZWCAD: `ductline_sized` + `ductline` 29/29. Cả hai bản build 0 lỗi 0 cảnh báo.
- Lựa chọn còn mở của A2: (a) "miệng gió" là mọi lá của cây (cả đầu cụt); (b) block ở lá: điểm chèn trong 400 mm hoặc lá nằm trong khung bao của block; chữ gần: 600 mm; lấy số đầu tiên theo đơn vị gió (CMH, m3/h, L/s đổi x3,6); LPM bỏ qua; (c) điền hàng loạt = ô trong dialog thiết lập (không nhớ lần sau; file thử đặt `fill=`) và nút Fill của bảng; (d) lá không số: tính 0, cờ, 150x150, vẫn Apply được khi có ít nhất một lưu lượng; (e) "một cỡ cố định" thêm đúng như mục 3.A (bỏ tag, dùng cỡ trong dialog); (f) quạt: chỉ cảnh báo khi lệch hơn 10 %, "co theo quạt" mặc định tắt; (g) cỡ gõ tay không làm cỡ các đoạn khác đổi, chỉ cảnh báo (v, Pa/m, trần); (h) preset theo mã hệ có nhiều nhất trong tag, không có thì preset dùng lần trước; trần v và R không nhớ giữa các lần (theo preset); (i) tag `HVACAI_FLOW` chỉ trên block ống thẳng, không trên co / tê. Thử tay: `docs/MANUAL_TESTS.md` T57, T58. Giai đoạn kế theo mục 6: B1/B2 (E sau).

**B1 xong 01/12 (máy `Admin`, chỉ lõi, không đụng lệnh nào).** File mới (đã duyệt ở mục 3.B): `cad_addin/src/WaterSizingCore.cs` (namespace `HvacAiCadAddin.Sizing`, dùng `FluidMathCore` / `FlowTreeCore` của A1), không phụ thuộc AutoCAD:
- `WaterPipeTable` (DN15..DN300, ID Schedule 40 của mục 3.B), `WaterSizingSettings` (dịch vụ `Chilled` / `Condenser`, ΔT 5 K, COP 5, đồng thời 1,0, cp 4,192, DN nhỏ nhất 20, ≤ DN50 chỉ v ≤ 1,2 m/s, > DN50 ≤ 400 Pa/m VÀ v ≤ 3 m/s, ghi chú v < 0,6), `WaterSizer`: `M3hPerKw` (0,1718 ở 5 K), `FlowM3hFromKw` (x `ThermalFactor` = 1 hoặc 1 + 1/COP, x đồng thời), `MaxFlowM3h(size, settings, out WaterLimit)` (nhị phân Darcy + Colebrook), `Select(m3/h)` (cỡ nhỏ nhất đạt tiêu chí, cờ `Minimum`, `NoFit`), `Evaluate` (v, Pa/m, cờ `VelocityOver`, `FrictionOver`, `VelocityLow` cho cỡ gõ tay), `SizeTree(FlowTree, settings, manualDn)`: nhu cầu lá tính bằng kW, lá về gốc, cỡ đoạn không nhỏ hơn cỡ nhánh dưới nó (`RaisedForBranch`), cỡ gõ tay giữ nguyên (`Manual`, `SmallerThanBranch`), lá không số = lưu lượng 0, DN20, `NoFlow`. Kết quả mỗi đoạn `WaterSizeResult` (DN, ID, m3/h, L/s, v, Pa/m, `AutoDn`, cờ); chỉ số theo mã nút (đoạn nối nút với cha).
- Test: `tests/PipeCoreTests/WaterSizingTests.cs` (viết lại Darcy + Colebrook độc lập trong test): DN100 30 m3/h ra 1,014 m/s và ≈104 Pa/m; 1 kW ở 5 K = 0,1718 m3/h; nước giải nhiệt x1,2 ở COP 5; lưu lượng tối đa mỗi DN tính lại từ công thức và đối chiếu bảng mục 3.B; chuyển quy tắc DN50/DN65 (DN32 ở 540 Pa/m vẫn chấp nhận, DN65 bị 400 Pa/m chặn); DN20 tối thiểu; cây nhỏ (ví dụ 128 kW = 22,0 m3/h = DN80), nước giải nhiệt, cỡ gõ tay. `run-core-tests.ps1 -Only Pipe`: 22344 qua, 0 lỗi (3 locale); hai bản build (AutoCAD, ZWCAD) 0 lỗi 0 cảnh báo.
- Lựa chọn còn mở của B1: (a) bảng chỉ tới DN300 như mục 3.B (template có layer tới DN600; thêm DN350-DN600 cần ID Schedule 40 do người dùng duyệt): vượt DN300 trả DN300 với cờ `NoFit`; (b) nước giải nhiệt dùng cùng ρ / ν / cp với nước lạnh (chưa có bảng riêng ở 32-37 °C); (c) hệ số đồng thời nhân vào từng đầu cuối (không áp lên tổng của nhánh); (d) cỡ gõ tay của đoạn trên có thể nhỏ hơn nhánh dưới: chỉ cảnh báo (`SmallerThanBranch`), không tự nâng; (e) ghi chú "tối thiểu DN20" chỉ khi một cỡ nhỏ hơn trong bảng đã đủ; (f) dịch vụ nước nóng dùng `Chilled` (cùng công thức, chỉ ΔT khác). Giai đoạn kế theo mục 6: B2 (`HVACWATERSIZE`; E sau).

**B2 xong 01/12 (máy `Admin`, AutoCAD 2023 và ZWCAD 2026). Đây là mốc cuối của kế hoạch A-D (chạy đủ bộ kiểm hai CAD).** Đúng dòng B2 của mục 6 và luồng mục 3.B; không có tool cầu nối (E để sau), không đổi lệnh khác. File mới (đã duyệt ở mục 3.B, thêm một file lõi không cần AutoCAD): `HvacWaterSize.cs` (lệnh `HVACWATERSIZE` + `WaterSizeOperation`: layer, cắt, nhãn), `WaterSizingUi.cs` (`WaterSizingForm` bảng, `WaterSizingSession`), `WaterSizeSettingsForm.cs` (dialog thiết lập + `WaterSizeStore` = `HVACWATERSIZE.settings`), `WaterNetworkCore.cs` (lõi: `WaterNetwork`, `WaterNetworkSizing`, `WaterSizeOptions`). Sửa thêm (chỉ thêm, hành vi cũ giữ nguyên): `FlowTreeCore.cs` (`FlowText.TryWater`, `TryTypedWater`), `TerminalReader.cs` (`ReadWater`), `PipeNetworkCore.cs` (`MultiLayerSplit`), `PipeDrawingLibrary.cs` (`ApplyLayers`; `SplitCurve` nhận danh sách điểm cắt và hàm chọn layer, `ApplyRun` gọi lại như cũ).
- Luồng: chọn LINE/LWPOLYLINE của một mạng (pickfirst hoặc chọn mới, lọc LINE/LWPOLYLINE) -> bấm đầu nhà máy (nút gần nhất của mạng hàn, `PipeSizeSettings.WeldTolerance`) -> dialog thiết lập (loại ống CHWS/CHWR/CWS/CWR/HWS/HWR, ΔT 5 K, COP 5, đồng thời 1,0, DN nhỏ nhất, ≤ DN50 v ≤ 1,2 m/s, > DN50 400 Pa/m và 3 m/s, kW điền cho đầu cuối không có số, tuỳ chọn nhãn + chiều cao chữ; nhớ ở `HVACWATERSIZE.settings`, test mode theo `HVACAI_TEST_SETTINGS`) -> bảng: trái các đầu cuối `T1..` (nguồn, ô kW gõ được: `2.2`, `15 kW`, `6.3 LPM`, `1.5 m3/h`; nút Fill điền hàng loạt), phải các đoạn `S1..` (S1 sát nhà máy): Load (kW), m3/h, Auto size, Size (gõ `50` hoặc `DN50` để đặt tay, dấu ✎, để trống = về tự động), v, Pa/m, Note; dòng tổng, ô Warnings; Settings... / Recalculate / Apply / Cancel; chọn hàng thì đoạn / đầu cuối sáng trắng trên bản vẽ (transient). Apply: layer `EIA_1 <loại> DN<n>` (nhập từ template, CWS/CWR/HWS/HWR tạo như `HVACPIPESIZE`), mỗi đường cong cắt **một lần** ở mọi chỗ đổi cỡ (`PlanSplits` từng nhóm cỡ, gộp bằng `MultiLayerSplit`; không cắt ở nút tee nếu hai bên cùng cỡ), một nhóm Undo; Cancel không ghi gì. Nhãn tuỳ chọn `DN80 / 18.4 m3/h` (DBText trên `EIA_1 PIPE ANNOTATIONS`, thay nhãn lần chạy trước, tag `HVACAI_WATERLABEL`). Cấp = hồi cùng cỡ: chạy lệnh hai lần (cấp rồi hồi) với cùng số kW.
- Đoạn = đường giữa hai nút (đầu hở, nút ba ống trở lên, gốc); góc cua không chia đoạn (một polyline có góc ở nhánh là một hàng, hai cạnh). Vòng lặp và phần không nối tới gốc: không đổi, báo ở Warnings. Lấy kW đầu cuối (`TerminalReader.ReadWater`, chỉ lá của cây): tên block (`Water-FCU 2.2 KW`, `Water Cassette Unit_2.5 kW`), chữ trong định nghĩa block và attribute (`15 kw`, `6.32 LPM`; số m3/h, CMH, L/s là gió nên bỏ), xdata `HVACAI_PLACED` của block, block nhãn `HVAC-NAME OF EQUIPMENTS` (trong 1500 mm), rồi TEXT/MTEXT gần đầu lá (600 mm); kW thắng LPM; LPM đổi ra kW theo ΔT (6,32 LPM = 2,2 kW ở 5 K). Không đụng `HVACQTO`: ống nằm trên `EIA_1 CHWS DN<n>` nên ra đúng dòng "Ống thép hàn mạ kẽm DN<n>, SCH40".
- Test: `tests/PipeCoreTests/WaterNetworkTests.cs` (146 kiểm x 3 locale; `run-core-tests.ps1 -Only Pipe`: 22 782 qua, 0 lỗi): đọc chữ (kW, LPM, bỏ m3/h gió, MTEXT, dấu phẩy), nhập tay (số trần = kW, âm / chữ bị từ chối), điền hàng loạt, cây đoạn (7 đoạn, góc cua một đoạn hai cạnh, độ dài, chiều), cỡ từng đoạn tính tay từ bảng lưu lượng tối đa của mục 3.B (DN20 / 32 / 40 / 65 / 65 / 80 / 80 cho tải 2,2 / 15 / 30 / 60 kW), không nhỏ đi về nhà máy, nước giải nhiệt x1,2, cỡ gõ tay nâng các ống phía trên, đầu cuối không số (DN20, cờ, cảnh báo), vòng lặp và phần không nối (báo, không ghi), gốc đặt ở một lá, cắt và layer theo cỡ (đường trục chỉ cắt ở chỗ đổi cỡ), tuỳ chọn (lưu / đọc, giá trị xấu giữ mặc định, `fill` chỉ đọc). Kịch bản `watersize` (`watersize.env`, thư mục `watersize.settings` với `labels=1`, `fill=30`): mạng CHWS trên `ROUGH` (trục 20 m, hai nhánh xuống có block `Water-FCU 2.2 KW` và `AHU-01` có `15 kw`, một nhánh polyline có góc kết thúc ở chữ `60 kW`, một nhánh không có số = điền 30 kW), gốc 0,0; ra 5 layer `EIA_1 CHWS DN20/32/40/65/80`, 6 ống (đường trục thành hai LINE, cắt ở x 12000), 7 nhãn, rồi `HVACQTO` ra thép DN20 4 m, DN32 3 m, DN40 6 m, DN65 17 m, DN80 12 m. Kiểm: kịch bản `watersize` 25 kiểm qua trên AutoCAD 2023 và trên ZWCAD, dump hai CAD trùng trong 0,01 mm (16 entity, cả nhãn). Mốc: AutoCAD 2023 scripted 717 qua, 0 lỗi, 27 KNOWN (39 → 40 kịch bản, kèm so dump ZWCAD); ZWCAD `-Suite all` 1 588 qua, 0 lỗi (smoke 16, duct 516, unit 28, oduriser 33, norm 37, scripted 342 + 8 KNOWN, bridge 398, palette 109, palette-form 109). Build hai bản 0 lỗi 0 cảnh báo.
- Sửa runner: `tests/Scripted/run-acad-scripted.ps1` xoá hẳn biến môi trường của kịch bản sau khi chạy nên `ductline_sized.env` (A2) làm mất `HVACAI_TEST_SETTINGS` mặc định cho các kịch bản sau nó (load, rooms... không tìm thấy `heat_load.py`); nay khôi phục giá trị cũ. Lỗi này chỉ lộ khi chạy cả bộ.
- Mốc kiểm đủ (cuối B): `run-core-tests.ps1` 99 078 qua, 0 lỗi (10 dự án); Python 125 test OK; `run-acad-scripted.ps1` (AutoCAD 2023) và `run-zw-tests.ps1 -Suite all` + so dump hai CAD: xem `docs/SESSION_HANDOFF.md` mục 4.0.
- Lựa chọn còn mở của B2: (a) bảng DN chỉ tới DN300 (vượt thì DN300, cờ `NoFit`, ghi ở Note); (b) gốc = nút gần nhất của mạng với điểm bấm (không giới hạn khoảng cách, in khoảng cách ở dòng lệnh); (c) đầu cuối = mọi lá của cây (kể cả đầu cụt); (d) nhãn mặc định tắt, một nhãn mỗi đoạn, `DN80 / 18.4 m3/h`; (e) lấy kW ưu tiên tên block, rồi chữ trong block, xdata `HVACAI_PLACED`, nhãn thiết bị, chữ gần; (f) chạy riêng cấp và hồi (mỗi lần một mạng); (g) cỡ gõ tay mất khi mở lại Settings; (h) vị trí chữ nhãn không đưa vào kỳ vọng (phụ thuộc số đo chữ của CAD). Thử tay: `docs/MANUAL_TESTS.md` T59, T60. Giai đoạn kế: E (cầu nối cho A/B, `HVACDUCT` gợi ý cỡ) để sau, chỉ khi người dùng muốn.

**Bảng ống thép của người dùng thay Schedule 40 (01/12).** `WaterPipeTable` nay là DN15..DN600 theo bảng "Thép hàn" của người dùng (D ngoài và độ dày "mạ"; ID = D - 2t trong code, DN700-1000 bỏ vì chưa có độ dày); `NoFit` khi vượt DN600. Lưu lượng tối đa mỗi cỡ (m3/h): DN20 1,561, DN25 2,492, DN32 4,349, DN40 5,900, DN50 9,423, DN65 21,15, DN80 32,40, DN100 65,14 (ID lớn hơn Schedule 40 nên DN65-DN150 nhận được nhiều hơn). Test B1/B2 tính lại; kịch bản `watersize` đổi chữ "60 kW" thành "80 kW" để trục chính vẫn đổi cỡ ở x = 12000 (DN80 tại 21,5 m3/h, DN65 tại 18,9); các cỡ nhánh A/B/C/D không đổi.

**E xong 01/12 (máy `Admin`, AutoCAD 2023 và ZWCAD 2026). Kế hoạch A-E đã hoàn tất.** Phạm vi do người dùng quyết: không tính cỡ trong `HVACDUCT` (Q7: "không tính kích thước"), nên bỏ "gợi ý cỡ lúc vẽ"; chỉ có cầu nối cho A và B và lệnh kiểm `HVACDUCTCHECK` (file mới `HvacDuctCheck.cs`, đã duyệt). Chỉ dùng lại mã có sẵn (`DuctSizingSession`, `WaterSizingSession`, `BridgeHandlers.cs`, `HVACAIRUN`), không file mới nào khác.
- `propose_ductline` có thêm `size_mode` (`tags` mặc định = đúng như cũ, câu trả lời không đổi; `fixed`; `calculate`) và, với `calculate`, `preset` (supply / return / emergency / process), `fill_cmh`, `terminals` [{point [x, y], cmh}]. Sau khi người dùng bấm đầu quạt (stage `waiting_user_pick`), bảng lưu lượng và cỡ của A2 mở trong CAD (stage mới `waiting_user_table`; dialog thiết lập bị bỏ qua, nút Settings trong bảng vẫn mở nó): cài đặt = giá trị nhớ của lệnh (chế độ test: mặc định) + trường của AI, không lưu. Số của AI thay số đọc được ở miệng gió gần nhất trong 500 mm (`TerminalMatch`, lõi, đã test); vị trí không khớp được báo trong `sizing.unmatched_terminals`. Người dùng sửa bảng, Apply (hoặc Cancel: câu trả lời `cancelled`, không vẽ gì), rồi preview + Yes/No như cũ. `sizing` trong câu trả lời: preset, số miệng gió và số có lưu lượng, các cỡ đã áp dụng.
- Tool mới `propose_water_sizes` (`pipe_type`, `plant_end` `pick` hoặc [x, y], `terminals` [{point, kw}], `fill_kw`, `delta_t`, `cop`, `diversity`, `min_dn`): chạy luồng B2 trong `HVACAIRUN` trên các đường đang chọn (bước đọc đường và dựng cây tách ra `WaterSizeOperation.ReadSources` / `BuildNetwork`, lệnh dùng chung); bảng B2 mở cho người dùng; Apply ghi layer DN (một nhóm Undo); câu trả lời `applied` / `cancelled` / `esc` kèm tổng kW, lưu lượng gốc, số đoạn theo DN và từng đoạn. Chờ lâu dùng `pending` / `cad_result` có sẵn.
- `HVACDUCTCHECK` (chỉ đọc): chọn block ống, lưu lượng từ xdata `HVACAI_FLOW` hoặc gõ một lần cho các ống không có tag, preset theo layer (không thì preset nhớ), `DuctChecker` (lõi trong `DuctSizingCore.cs`) cho v, Pa/m, trạng thái ok / warning (từ 90 % giới hạn, tỷ lệ cạnh) / OVER / no flow; in danh sách và tô màu tạm xanh / vàng / đỏ / xám đến khi Enter. Vai trò chính / nhánh suy từ lưu lượng (từ 50 % lưu lượng lớn nhất là chính), chưa phân biệt ống cuối.
- MCP: mô tả hai tool, `schemas.py` (`sizing_note`), prompt `hvac_assistant` (bước 4 và 4b), `docs/AI_BRIDGE_GUIDE.md`; 23 tool.
- Test (không nới lỏng): `Step6ArgsTests` `SizingArgs` (đối số mới và tool, bảng 13 tool, stage mới), `test_bridge.py` `SizingTests` (6 test; Python 131 test OK), `DuctSizingTests` `dc check evaluation` / `dc terminal matching` (số tính tay và bằng Darcy + Colebrook + Huebscher độc lập), kịch bản `bridge_ductline_sized` và `bridge_watersize` (dump `same_as` `ductline_sized` / `watersize`, workbook cùng), `ductcheck`, lần chạy `sized` của `run-replay.ps1` (dùng chung với bộ `bridge` của ZWCAD qua `BridgeScripts.ps1`, kiểm bằng `check_sized`). Chạy: `run-core-tests.ps1 -Only Bridge,Duct,Pipe`, Python, `run-replay.ps1`, các kịch bản mới trên AutoCAD, `run-zw-tests.ps1 -Suite bridge`.
- Lựa chọn còn mở của E: (a) tool đưa số vào bảng chứ không có chế độ "AI chọn cỡ" (cố ý); (b) khớp miệng gió theo vị trí trong 500 mm, vị trí thừa chỉ được báo; (c) `HVACDUCTCHECK` hỏi MỘT lưu lượng chung cho ống không có tag (kiểm một đoạn / một nhánh một lần); (d) vai trò chính / nhánh theo 50 % lưu lượng lớn nhất; (e) `HVACDUCTCHECK` chỉ đọc block ống thẳng (`REC_` / `Round D`), không đọc phụ kiện (đa tuyến `HVACAI_FITTING`).
