# Kế hoạch Phase 2: cầu nối add-in với bản vẽ đang mở

Lập ngày 29/11/2026 theo quyết định A6 của người dùng. **Đã duyệt ngày 29/11/2026, làm MVP trước**
(cầu nối + `propose_norm`, `propose_ductline`, `export_boq`), rồi mới đến phòng → tải → dàn lạnh →
tuyến. Các câu trả lời của người dùng nằm ở mục 8; các mục dưới đã sửa theo đó. **Bước 1–5 xong 29/11: MVP
xong phần máy PC** (xem "Tiến độ" cuối mục 7). Hướng dẫn dùng: `docs/AI_BRIDGE_GUIDE.md`. **Bước 6 xong 30/11 phần máy PC**
(người dùng cho làm trước khi thử tay MVP). **Bước 7 (ZWCAD) xong 30/11 trên máy Admin** (xem "Tiến độ"). **Cả 7 bước
đã xong; chỉ còn người dùng thử tay** (`docs/MANUAL_TESTS.md`, phần 1 và 1b, T31–T32, T40, T45–T47).
Bản này chi tiết
hoá mục "Phase 2" trong `docs/AI_MCP_PLAN.md` và chọn **cách B** ở mục 4.1.7 của
`docs/SESSION_HANDOFF.md`: `HVACNORM`, `HVACDUCTLINE` và `HVACQTO` thành tool chạy trên **bản vẽ
đang mở**, không dùng `process_drawing` headless (cách A). Host là **VS Code + GitHub Copilot agent
mode** (`.vscode/mcp.json`), không phải Claude Desktop. Phần chỉnh `mcp_server.py` đang làm song song
(annotations, progress, structured output, prompt, dò registry) được coi là đã có.

## 1. Mục tiêu và "Xong khi"

**Mục tiêu:** từ Copilot, AI làm việc trên bản vẽ đang mở trong AutoCAD (hoặc ZWCAD) bằng các
Core/Writer đã có. Mọi thao tác ghi vẫn được preview trong CAD và người dùng bấm Yes/No ngay tại CAD.
AI không bao giờ nhận file DWG.

**Xong khi** các kịch bản sau chạy được trong Copilot, trên AutoCAD 2021/2024 (máy PC) và trên ZWCAD
2026 (máy Admin), với điều kiện add-in đã nạp và người dùng đã gõ `HVACAIBRIDGE`:

1. **Phòng → tải → dàn lạnh trên vùng đang chọn.** Người dùng quét chọn một mặt bằng, rồi nói "tìm
   phòng vùng đang chọn, layer tường là A-WALL và A-COLS, tính tải, đặt dàn lạnh".
   - AI gọi `cad_selection`, rồi `propose_rooms`. CAD hiện preview, người dùng bấm Yes.
   - AI gọi `cad_tagged(kind="rooms")`, rồi `propose_loads`. Người dùng bấm Yes.
   - AI gọi `propose_units`. Người dùng bấm Yes.
   - Mỗi bước là một nhóm Undo; bấm U một lần thì mất đúng bước đó.
2. **Chuẩn hoá ống của tư vấn khác.** Trên bản sao M-1-07~10, người dùng chọn vùng thoát nước và nói
   "chuẩn hoá theo map M1-thoat-nuoc".
   - AI gọi `propose_norm(map_name=...)`. AI nhận thống kê và lỗi, CAD hiện preview màu như
     `HVACNORM`, người dùng bấm Yes.
   - Nếu chưa có map, lần gọi đầu trả về đề xuất (`needs_map`). AI hỏi người dùng, rồi gọi lại với
     `layer_map` và `map_name`.
3. **Vẽ ống gió nét đơn.** Trên bản sao M-4-12~14, người dùng chọn một mạng EA và nói "vẽ ống gió".
   - AI gọi `propose_ductline`. CAD hỏi "Pick the start of the network", người dùng **bấm đầu quạt
     trong CAD**.
   - Preview hiện ra, người dùng bấm Yes. AI nhận số tuyến vẽ được, số tuyến lỗi và lý do.
4. **Xuất BOQ cho vùng chọn.** Người dùng nói "xuất BOQ vùng này, hệ số dự phòng 1,05". AI gọi
   `export_boq`. **CAD hiện hộp Save** (như `HVACQTO`), người dùng chọn thư mục và tên file. AI nhận
   đường dẫn file `.xml` cùng tóm tắt số dòng theo nhóm. File giống hệt file `HVACQTO` ghi với cùng
   thiết lập. Nếu người dùng bấm Cancel ở hộp Save, AI nhận `answer: "cancelled"` và không có file.
5. Khi chạy hai CAD cùng lúc, AI hỏi người dùng muốn dùng phiên nào, không tự chọn. Khi CAD đang
   bận lệnh khác, tool chờ có giới hạn rồi báo `busy`. Mọi yêu cầu và câu trả lời Yes/No có trong log.
6. **Chưa chọn gì.** Nếu người dùng gọi một tool cần vùng chọn mà trong CAD chưa chọn gì, tool từ
   chối ngay (`nothing_selected`), CAD không hỏi gì và không chạy lệnh nào. AI nhắc người dùng chọn
   đối tượng trong CAD rồi gọi lại.

## 2. Kiến trúc

```
Copilot (VS Code) ─MCP stdio─► mcp_server.py ─► aitools/bridge.py ─named pipe─► add-in (CAD)
                                   │ chạy arch_rooms / heat_load / mep_normalize   │ Idle: đọc
                                   ▼ trên DXF snapshot (thư mục work, cục bộ)        ▼ HVACAIRUN: preview, Yes/No, Writer
```

### 2.1 Kênh truyền: named pipe

| Cách | Ưu | Nhược |
|---|---|---|
| **Named pipe** (chọn) | Chỉ trong máy. ACL theo user. Không mở cổng, không bị firewall hỏi. Có sẵn trong .NET 4.8 (`System.IO.Pipes`), pywin32 đã có trong venv | Cần tự chia khung thông điệp |
| HTTP localhost (`HttpListener`) | Dễ thử bằng curl | Cần `netsh urlacl` hoặc quyền admin. Mọi tiến trình trong máy gọi được. Có thể đụng cổng |
| COM của CAD (pywin32) | Không cần sửa add-in | Không gọi được Core/Writer của add-in. Chậm. Bị `RPC_E_CALL_REJECTED`. ROT dễ nối nhầm phiên (mục 7.5) |
| Thả file + polling | Đơn giản nhất | Chậm, khó báo tiến độ và huỷ |

- **Tên pipe theo từng phiên:** `\\.\pipe\HvacAiCad-<pid>`, không dùng một tên chung
  `\\.\pipe\HvacAiCad`, vì hai CAD sẽ tranh nhau một tên.
- **ACL:** `PipeSecurity` chỉ cho SID của user hiện tại và chặn SID `NETWORK` (S-1-5-2).
  `PipeOptions.CurrentUserOnly` không có trong .NET 4.8.
- **Số kết nối:** tối đa 2 instance (hai cửa sổ VS Code). Mọi yêu cầu vẫn đi qua một hàng đợi.

### 2.2 Giao thức

Mỗi dòng là một đối tượng JSON UTF-8 (NDJSON), tối đa 4 MB một dòng. Dữ liệu lớn đi qua file trong thư
mục work, trong JSON chỉ có đường dẫn.

- **Bắt tay:** client gửi `{"v":1,"type":"hello"}`. Server trả `cad` (AutoCAD/ZWCAD), `cad_version`,
  `pid`, `addin_version`, `protocols:[1]`, danh sách tool, `drawing` (chỉ tên file).
  Nếu không có version chung, Python báo `ToolError` "khởi động lại CAD với add-in mới".
- **Yêu cầu:**
  `{"v":1,"type":"request","id":"<uuid>","tool":"propose_norm","args":{...},"privacy":"redact","queue_timeout_s":120,"user_timeout_s":600,"expect_drawing":"M-1-07.dwg"}`.
- **Trả lời** (cùng `id`), theo thứ tự:
  - `ack` (đã xếp hàng, vị trí trong hàng);
  - `progress` (`waiting_cad_idle`, `waiting_user_pick`, `waiting_yes_no`,
    `waiting_save_dialog`, `running_python`). Không có `waiting_user_selection`: cầu nối không bao
    giờ hỏi người dùng chọn đối tượng (quyết định 29/11, mục 8);
  - đúng một `result {ok:true, data}` hoặc `error {code, message}`.
- **Mã lỗi:** `bad_request`, `bad_args`, `unknown_tool`, `version`, `busy` (CAD bận quá
  `queue_timeout_s`), `no_document`, `document_changed` (khác `expect_drawing`), `cancelled`
  (yêu cầu bị huỷ trước khi chạy), `nothing_selected` (pickfirst trống, xem mục 2.3), `failed`.
- **Từ chối của người dùng không phải lỗi.** No/Esc ở câu hỏi Yes/No, và Cancel ở hộp Save của
  `export_boq`, trả `result {ok:true, data:{answer:"no"|"esc"|"cancelled"}}`, để AI biết người dùng
  đã cố ý dừng và không tự gọi lại.
- **Huỷ:** `{"type":"cancel","id":...}` bỏ yêu cầu còn trong hàng. Yêu cầu đã chạy thì không huỷ từ
  xa; người dùng trả lời No hoặc Esc trong CAD.
- **Quá `user_timeout_s`:** Python trả `{status:"pending", id}` cho AI. Add-in vẫn ghi kết quả cuối,
  và tool `cad_result(id)` đọc lại được. Cách này phòng trường hợp Copilot ngắt tool call quá lâu (xem
  Rủi ro).
- **JSON phía C#:** dùng `DataContractJsonSerializer` (`UseSimpleDictionaryFormat`), như
  `NormExchangeCore.ToJson`. Mỗi thông điệp được đọc hai lượt: lượt đầu lấy phong bì (`v`, `id`,
  `tool`), lượt sau đọc `BridgeRequest<TArgs>` có kiểu riêng của tool. Không dùng
  `JavaScriptSerializer`, vì .NET 8 không có nó (để mở đường cho AutoCAD 2025+).

### 2.3 Đưa yêu cầu lên luồng chính của CAD

- **Luồng pipe:** một luồng nền chỉ đọc và ghi pipe, đẩy yêu cầu vào `BridgeQueue`. Luồng này không
  bao giờ đụng vào `Database`.
- **Sự kiện `Application.Idle`** chạy trên luồng chính. Nó lấy một yêu cầu khi đủ cả năm điều kiện:
  - hàng đợi có yêu cầu;
  - không có yêu cầu nào đang chạy;
  - `MdiActiveDocument != null`;
  - `Application.GetSystemVariable("CMDACTIVE")` bằng 0;
  - `Editor.IsQuiescent`.
- **Tool đọc** (không prompt, không ghi) chạy ngay trong Idle, trong một
  `using (doc.LockDocument())` và một transaction kiểu OpenClose. Vì không chạy lệnh nào, chúng
  không tạo bước Undo.
- **Tool cần prompt hoặc ghi** chạy theo các bước sau:
  - Idle đặt yêu cầu vào `pending`, rồi gọi `doc.SendStringToExecute("_.HVACAIRUN ", true, false, false)`.
    Chuỗi kết thúc bằng dấu cách, không dùng `\n` ở đầu. Lý do: Enter ở dấu nhắc trống sẽ lặp lại
    lệnh trước.
  - `HVACAIRUN` là lệnh ẩn với `CommandFlags.UsePickSet | NoHistory`. Nó lấy `pending` rồi chạy.
    Ngữ cảnh lệnh tự khoá document, nên mỗi yêu cầu có đúng một document lock. Theo CLAUDE.md, một
    lệnh là **một nhóm Undo**; việc nạp layer từ template cũng nằm trong nhóm đó.
  - Nếu sau 5 s `HVACAIRUN` chưa chạy (người dùng gõ chen vào, hoặc ZWCAD làm mất chuỗi), add-in trả
    `error failed` và ghi log.
- **Vùng chọn:** vùng chọn chỉ đến tool qua **pickfirst** (vùng người dùng đã chọn trong CAD trước
  khi hỏi AI). Đọc bằng `SelectImplied` (cần kiểm trong Idle; nếu không được thì giữ bản sao qua
  `Document.ImpliedSelectionChanged`). Cầu nối **không bao giờ** gọi `GetSelection`.
  - Khi pickfirst trống, tool cần vùng chọn (`cad_selection`, mọi `propose_*`, `export_boq`) bị từ
    chối **ngay trong Idle**, trước khi đặt `pending` hay gửi
    `HVACAIRUN`: add-in trả `error nothing_selected`, CAD không hiện dấu nhắc nào và không có bước
    Undo nào.
  - Python đổi lỗi đó thành `ToolError` có lời dặn cho AI: "Chưa có đối tượng nào được chọn trong
    <CAD>. Hãy nhờ người dùng chọn vùng cần xử lý trong CAD (quét chọn), rồi gọi lại tool." AI không
    được tự gọi lại khi người dùng chưa trả lời.
  - `HVACAIRUN` có `CommandFlags.UsePickSet`, nên giữ được pickfirst khi vào lệnh. Nó đọc lại
    `SelectImplied`; nếu lúc đó vùng chọn đã trống (người dùng bấm Esc giữa chừng) thì cũng trả
    `nothing_selected`, không hỏi chọn.
  - Thông tin gửi kèm (số đối tượng, bbox) lấy từ đúng vùng chọn này, để AI xác nhận lại với người
    dùng nếu cần.

### 2.4 Phiên, vòng đời, log

- **Đăng ký phiên:** `HVACAIBRIDGE` có các lựa chọn `[Start/Stop/Status]`. Start ghi
  `%LOCALAPPDATA%\HvacAiCad\bridge\sessions\<pid>.json` (`cad`, `version`, `pid`, `pipe`,
  `started`). Stop xoá file đó. Python bỏ qua file có pid không còn sống, hoặc pid không trả lời
  `hello`.
- **Chọn phiên:**
  - Một phiên thì dùng luôn.
  - Từ hai phiên trở lên, mọi tool `cad_*`/`propose_*`/`export_boq` bắt buộc có `session` (pid). Thiếu
    `session` thì lỗi kèm danh sách phiên (CAD, version, tên bản vẽ đang mở), để AI **hỏi người dùng**.
    Không bao giờ tự chọn phiên mới nhất.
- **Tự khởi động** (quyết định 29/11: bật bằng tay với `HVACAIBRIDGE`): có lựa chọn `autostart` trong `%APPDATA%\HvacAiCadAddin\HVACAIBRIDGE.settings`,
  mặc định tắt. Add-in hiện chưa có `IExtensionApplication`. Nếu bật, cần thêm một lớp `Initialize`
  nhỏ để start sau khi nạp. Server dừng khi CAD thoát, qua `Terminate` hoặc
  `DocumentManager` / `QuitWillStart`.
- **Log:** mỗi yêu cầu là một dòng trong `%LOCALAPPDATA%\HvacAiCad\bridge\log\<ngày>.jsonl`, gồm thời
  gian, phiên, id, tool, args (map, layer, thiết lập; không có hình học), thời lượng, trạng thái,
  **câu trả lời Yes/No/Esc**, các số đếm kết quả và file snapshot. Đây là dữ liệu cho vòng dữ liệu
  của Phase 3. Python cũng ghi `bridge.jsonl` trong thư mục work.

## 3. Danh sách tool

Các tool mới (Python, trong `aitools/cad_tools.py`) đều nhận `session` (tuỳ chọn) và `privacy_mode`.

**Đọc (`readOnlyHint`):**

| Tool | Trả về |
|---|---|
| `cad_sessions()` | Các phiên đang chạy (không cần pipe nếu chỉ đọc file phiên, rồi `hello`) |
| `cad_drawing_info()` | CAD và version, tên bản vẽ, `INSUNITS`, extents, layer (tên, số đối tượng, khoá/tắt), số đối tượng theo app `HVACAI_*` |
| `cad_selection(snapshot=false)` | Vùng chọn hiện tại: số đối tượng theo loại và layer, bbox. `snapshot=true` ghi DXF của vùng chọn (`WblockCloneObjects`, như `NormExchange.WriteSnapshot`) cùng `handles.json` vào `work\bridge\<id>\`, và chỉ trả đường dẫn, để các tool Phase 1 (`layer_profile`, `render_region`, `mep_map`) chạy trên đó |
| `cad_tagged(kind, region?)` | `rooms` / `loads` / `units` / `odu` / `risers` / `drafts` / `norm_tags`: giá trị xdata (`HVACAI_ROOM`, `_LOAD`, `_PLACED`, `_ODU`, `_RISER`, `_DRAFT`, `_PIPE`/`_DUCT`), handle, diện tích, kW |
| `cad_result(id)` | Kết quả cuối của một yêu cầu đã trả `pending` |

**Đề xuất (`destructiveHint`, preview + Yes/No trong CAD, một nhóm Undo):**

| Tool | Đầu vào | Luồng |
|---|---|---|
| `propose_rooms` | `wall_layers`, `max_opening=1800`, `dry_run` | Snapshot vùng chọn → Python `arch_rooms.run_request` (do MCP server chạy, như `find_rooms`) → `apply_rooms(result.json)` → preview như `HVACROOMS` → Yes → `RoomsWriter.Write` (thay phòng cũ trong bbox) |
| `propose_loads` | `type_overrides`, `w_per_m2`, `safety_factor`, `dry_run` | `cad_tagged rooms` trong vùng chọn → `heat_load.py` → `apply_loads` → bảng tóm tắt trên dòng lệnh → Yes → `LoadWriter.Write` + CSV như `HVACLOAD` |
| `propose_units` | `max_kw=16`, `max_units=6`, khoảng hở | `UnitPlacementCore` trong add-in → preview → Yes → `UnitPlacementWriter.Write` |
| `propose_routes` | `kinds[]` (refrig/drain/power), `target` = `"pick"`, `"shaft"` hoặc `[x,y]`, `mode` | `RouteDraftCore` → preview → Yes → `RouteDraftWriter.Write`. `"pick"` cho người dùng bấm điểm đích |
| `propose_norm` | `map_name` hoặc `layer_map` (+ `map_name` để lưu), `min_confidence`, `fix_overrides`, `erase_duplicates`, `move_to_standard`, `dry_run` | Snapshot → `mep_normalize` (dùng lại `aitools/mep.py`) → nếu không có map thì trả `needs_map` cùng đề xuất → `apply_norm` → `NormPlanner.Plan` → preview màu như `HVACNORM` → Yes → nạp layer template → `NormWriter.Write` |
| `propose_ductline` | `default_size="300x300"`, `default_layer`, `weld_tolerance=100`, `erase_lines=false` | Vùng chọn (lọc LINE...SPLINE) → **người dùng bấm đầu quạt/AHU trong CAD** → `DuctLinePlanner.Plan` → preview → Yes → `DuctLineWriter.Write` |
| `export_boq` | `contingency_factor`, `gauge_bands?`, `shaft_pipes[]?`, `file_name?` (chỉ là tên gợi ý trong hộp Save, không có thư mục) | Chạy qua `HVACAIRUN` (vì có hộp Save). Đọc vùng chọn → `TakeoffAggregator.Aggregate` → **hộp Save của CAD** (`Editor.GetFileNameForSave`, như `HVACQTO`; tên gợi ý `file_name` hoặc `HVAC_Quantity_Takeoff.xml`) → OK → `TakeoffWorkbookWriter.Write` vào đúng file người dùng chọn → `answer:"saved"` + đường dẫn + số dòng theo nhóm. Cancel → `answer:"cancelled"`, không ghi file. Không ghi vào bản vẽ nên không có Yes/No. Xem "Luồng `export_boq`" bên dưới |

**Kết quả trả về** của một đề xuất gồm:
- `answer`: `yes` / `no` / `esc` / `nothing_to_do` (với `export_boq`: `saved` / `cancelled`);
- các số đếm từ summary có sẵn: `NormWriteSummary`, `DuctLineWriteSummary`, số phòng, số dàn,
  `TakeoffResult` theo nhóm;
- các lỗi đầu tiên, có toạ độ;
- `undo: "U một lần"`.

**Chạy lệnh có dialog mà không hiện dialog:**
- Tool truyền thiết lập. Dialog thiết lập (vd. `TakeoffSettingsForm`) không hiện. Add-in dựng đối
  tượng thiết lập có sẵn: `NormSettings`, `DuctLineOptions`,
  `TakeoffOptions`, `RoomsSettings`, `LoadSettings`, `UnitSettings`, `RouteDraftSettings`.
  - Giá trị nền là `XxxSettingsStore.Load()`, tức giá trị người dùng nhớ lần trước.
  - Tool chỉ ghi đè những trường được truyền vào.
  - Giá trị sai bị trả `bad_args`, dùng các hàm kiểm tra như `DuctLineOptions.IsValid`.
- Cầu nối **không** gọi `Save()`, nên không đổi giá trị nhớ của dialog (quyết định 29/11, câu 5).
  Ngoại lệ duy nhất là map dự án, khi người dùng đồng ý lưu với `map_name`.
- **Không dùng `DialogHost`/`TestMode` để tự bấm OK.** Hai thứ đó dành cho test: chúng lấy giá trị mặc
  định và che mất lựa chọn của người dùng.
- Có thể thêm lựa chọn `show_dialog=true` để mở dialog thật, điền sẵn giá trị của AI, cho người dùng
  sửa. Phần này không thuộc MVP.

**Những gì vẫn tương tác trong CAD:**
- chọn đối tượng, **trước khi** hỏi AI (cầu nối không hỏi chọn; vùng chọn trống thì tool từ chối,
  mục 2.3);
- điểm gốc ống gió;
- điểm đích của tuyến (`target="pick"`);
- Yes/No của mọi đề xuất;
- hộp Save của `export_boq`, **mỗi lần** (quyết định 29/11).

**Luồng `export_boq`** (quyết định 29/11: hộp Save hiện mỗi lần, không tự lưu vào
`%LOCALAPPDATA%`):
1. Idle kiểm pickfirst; trống thì `nothing_selected` (mục 2.3). Có thì đặt `pending` và gửi
   `HVACAIRUN`, vì `GetFileNameForSave` là một dấu nhắc nên phải chạy trong ngữ cảnh lệnh.
2. `HVACAIRUN` đọc vùng chọn và tổng hợp (`TakeoffReader.Read` + `TakeoffAggregator.Aggregate`)
   **trước** khi hỏi Save, để lỗi `bad_args` hoặc "không có gì để xuất" (`nothing_to_do`) đến trước
   khi người dùng phải chọn file.
3. Gửi `progress waiting_save_dialog`, rồi mở hộp Save của CAD (cùng tiêu đề, bộ lọc `*.xml` và tên
   gợi ý như `HVACQTO`; thư mục đầu như `HVACQTO`, cầu nối không lưu giá trị nhớ nào). Với `FILEDIA=0` CAD hỏi tên
   file trên dòng lệnh, như `HVACQTO`.
4. OK → ghi workbook → `result {answer:"saved", path, rows_by_group, ...}`. Đường dẫn trả AI theo
   chế độ bảo mật (ở `redact`/`numbers_only` chỉ tên file). Cancel/Esc → `result
   {answer:"cancelled"}`, không ghi file; đây là kết quả, không phải `error cancelled` (mã đó dành
   cho yêu cầu bị huỷ khi còn trong hàng).
5. **Với `pending`/`cad_result`:** hộp Save chờ người dùng như câu hỏi Yes/No, nên cũng tính vào
   `user_timeout_s`. Quá hạn thì Python trả `{status:"pending", id}`; hộp Save vẫn mở trong CAD, và
   khi người dùng bấm OK hoặc Cancel, add-in ghi kết quả cuối (`saved` + đường dẫn, hoặc
   `cancelled`) để `cad_result(id)` đọc lại. Trong lúc đó yêu cầu khác vẫn xếp hàng (mỗi lúc chỉ một
   yêu cầu chạy).
6. Ghi đè: hộp Save của CAD hỏi khi file đã có (cần kiểm trên cả hai CAD). File đang mở trong Excel thì ghi lỗi → `error
   failed` kèm lời nhắc đóng file trong Excel rồi gọi lại.
7. TestMode/replay: như `HVACQTO`, đường dẫn lấy từ `HVACAI_TEST_WORK` thay cho hộp Save; trường hợp
   Cancel được giả lập bằng `HVACAI_TEST_ANSWER=cancel`.

**Tách giao diện khỏi logic** (giữ nguyên hành vi của lệnh; mỗi file thêm một lớp `internal static`,
lệnh và cầu nối cùng gọi lớp đó):
- `HvacNorm.cs`: thêm `NormOperation`, gồm `Snapshot`, `Analyze(python, request)`,
  `Plan(result, settings, template)`, `Confirm` (từ `Confirm` private) và `Apply` (nạp layer +
  `NormWriter`). Thông báo đi qua `Action<string> log` thay cho `editor.WriteMessage`.
- `HvacDuctLine.cs`: thêm `DuctLineOperation`, gồm `ReadCurves(ids)`, `Plan(curves, root, options)`,
  `Confirm` và `Write`.
- `HvacQuantityTakeoff.cs`: thêm `TakeoffReader.Read(transaction, ids)` (vòng lặp đọc block và curve
  hiện có) và `TakeoffRun.Export(path, options)`. Phần kiểm tra trong `TakeoffSettingsForm` chuyển
  sang `TakeoffOptions.Validate`.
- `HvacRooms.cs`, `HvacLoad.cs`, `HvacPlaceUnits.cs`, `HvacRouteDraft.cs`: tách tương tự. Các hàm
  private `EarlierRoomEntities`, `LabelCandidates`, đọc phòng và tag thành `internal`, rồi gom vào
  `RoomsOperation`, `LoadOperation`, `UnitOperation`, `RouteDraftOperation`.
- File mới `ProposalConfirm.cs`: dùng chung cho preview và hỏi Yes/No (`PipeTransients` +
  `GetKeywords`), trả `ConfirmAnswer` để log. Trong TestMode, câu trả lời lấy từ
  `HVACAI_TEST_ANSWER`, dùng cho test headless.

## 4. Đọc trực tiếp qua COM (`live_layers`, `live_selection`, `find_rooms_in_selection`)

**Đề xuất: không làm.** Khi đã có cầu nối, cả ba tool đều có bản tương đương:
- `live_layers` → `cad_drawing_info`;
- `live_selection` → `cad_selection`;
- `find_rooms_in_selection` → `propose_rooms(dry_run=true)`.

Lý do bỏ COM:
- Thêm một đường thứ hai phải giữ cho cả AutoCAD và ZWCAD (`ZWCAD.Application`).
- Chậm với bản vẽ lớn.
- Bị `RPC_E_CALL_REJECTED` khi CAD bận.
- ROT dễ nối nhầm phiên (mục 7.5).

COM chỉ đáng làm nếu người dùng muốn hỏi AI khi chưa nạp add-in; câu hỏi đó thì Phase 1 (DXF) đã
trả lời được.

## 5. An toàn

- **Không có tool chạy lệnh hay LISP tuỳ ý.** Cầu nối chỉ có bảng tool cố định ở mục 3.
  `HVACAIRUN` chỉ chạy yêu cầu đang `pending` do chính add-in đặt; gõ tay thì lệnh không làm gì.
- **Mọi lần ghi vào bản vẽ** đều qua preview transient, rồi Yes/No ở dòng lệnh CAD, trong **một nhóm
  Undo** cho mỗi đề xuất. No hoặc Esc thì không ghi gì. `export_boq` không ghi vào bản vẽ; nó chỉ
  ghi file `.xml` mà người dùng chọn trong hộp Save của CAD. AI chỉ gợi ý tên file, không chọn thư
  mục.
- **Kiểm tra trước khi ghi:** snapshot và kết quả apply phải cùng bản vẽ và cùng phiên. Handle bị xoá
  hoặc đổi từ lúc chụp được đếm là `Missing`, như `NormWriter` đang làm. Layer bị khoá thì bỏ qua
  đối tượng.
- **Chế độ bảo mật:**
  - Python áp `privacy.effective_mode` lên mọi kết quả từ cầu nối: tên phòng, tên block, chữ,
    đường dẫn (chỉ tên file).
  - Add-in cũng nhận `privacy` trong yêu cầu, và ở `numbers_only` thì không gửi chữ (hai lớp bảo vệ).
  - Tên layer tuân theo cùng quy tắc Phase 1.
- **Không gửi DWG cho AI.** Snapshot DXF chỉ nằm trong thư mục work trên máy, AI chỉ thấy tóm tắt.
  Tool không nhận đường dẫn ghi tuỳ ý.
- Pipe chỉ dành cho user hiện tại (ACL), không nghe qua mạng. Mọi yêu cầu đều có log.

## 6. AutoCAD và ZWCAD

| API / thành phần | AutoCAD 2021/2023/2024 | ZWCAD 2026 |
|---|---|---|
| `System.IO.Pipes`, `PipeSecurity`, `DataContractJsonSerializer` | .NET 4.8, không phụ thuộc CAD | Như AutoCAD (ZWCAD chạy CLR 4.8 64-bit, đã kiểm) |
| `Application.Idle` | Có | Có (kiểm 30/11 bằng lần chạy trực tiếp của suite `bridge`: tool đọc trả lời trong 0,1–0,2 s cùng timer 250 ms) |
| `GetSystemVariable("CMDACTIVE")`, `Editor.IsQuiescent` | Có | Có (kiểm 30/11, `bridge` live) |
| `Document.LockDocument` | Có (quanh tool đọc của cầu nối) | Có (kiểm 30/11, `bridge` live trên tài liệu thật của ZWCAD) |
| `SendStringToExecute` | Có (HVACSTRETCH dùng) | Có. **Lỗi đã biết:** khi chạy bằng script và đang có lệnh, ZWCAD bỏ dấu xuống dòng đầu. Cầu nối chỉ gửi khi `CMDACTIVE=0` và kết thúc chuỗi bằng dấu cách, và đã kiểm 30/11: `HVACAIRUN` bắt đầu sau ~0,02 s, không cần shim. (Nếu lỗi thì shim `#if ZWCAD` thử `DocumentCollection.ExecuteInCommandContextAsync` (có hay không trên ZWCAD: chưa kiểm)) |
| `TransientManager` (preview) | Có | Có (đã kiểm) |
| `GetKeywords` / `GetPoint` / `GetSelection` / `SelectImplied` | Có | Có (scripted suite đã dùng) |
| `PointMonitor` | Không dùng trong cầu nối | Đọc vị trí chuột thật, không đọc điểm nhập từ script. Cầu nối không dùng nên không bị ảnh hưởng |
| `IExtensionApplication` (autostart) | Có | Chưa kiểm. Mặc định tắt |

- **Shim:** dự kiến không cần `#if ZWCAD`. Chỉ thêm khi test ZWCAD chứng minh `SendStringToExecute`
  hoặc `Idle` khác với AutoCAD.
- **Hai bản build:** build cả `HvacAiCadAddin.csproj` và `HvacAiCadAddin.Zw.csproj` trước khi báo xong.
  `ZwMap.targets` tự đổi namespace cho file mới.
- **Test:**
  - Kênh truyền và hàng đợi không phụ thuộc CAD. Chúng được test bằng console C# qua pipe thật trong
    một tiến trình.
  - accoreconsole không có vòng lặp Idle cho người dùng và kết thúc khi hết script, nên **không làm
    server tương tác được**.
  - Để test headless, thêm `HVACAIBRIDGE _Replay <requests.jsonl> <responses.jsonl>`. Lệnh này đưa
    các yêu cầu từ file qua đúng bộ điều phối và handler trong ngữ cảnh lệnh. Prompt (điểm gốc ống
    gió) được trả bằng các dòng script tiếp theo; Yes/No lấy từ `HVACAI_TEST_ANSWER`.
  - Chạy replay trên AutoCAD (accoreconsole, máy PC: 2021/2024) và trên ZWCAD (một instance riêng,
    suite mới `-Suite bridge` của `run-zw-tests.ps1`, **trên máy Admin**, vì máy PC không cài ZWCAD).
  - `Idle` + `HVACAIRUN` + pipe thật chỉ test tay được, trên từng CAD.
- **AutoCAD 2025+ (.NET 8):** ngoài phạm vi (giữ quyết định bỏ R25+). Thiết kế vẫn tránh API không có
  trong .NET 8 (không dùng `JavaScriptSerializer`; ACL dùng `NamedPipeServerStreamAcl` khi port). Phía
  Python bỏ qua phiên R25+ nếu có.

## 7. File, các bước, test, rủi ro

**File mới (C#, trong `cad_addin/src/`):**
- `BridgeCore.cs`: không phụ thuộc CAD. Gồm thông điệp DataContract, khung NDJSON, phiên bản, mã lỗi,
  `BridgeQueue` (trạng thái, timeout, huỷ), file phiên, ghi log JSONL.
- `BridgePipeServer.cs`: `System.IO.Pipes` + ACL, chạy luồng nền.
- `HvacAiBridge.cs`: các lệnh `HVACAIBRIDGE` / `HVACAIRUN`, bộ điều phối Idle, handler đọc.
- `BridgeHandlers.cs`: ánh xạ args vào thiết lập, gọi các lớp `*Operation`.
- `ProposalConfirm.cs`.

**File sửa:** `HvacNorm.cs`, `HvacDuctLine.cs`, `HvacQuantityTakeoff.cs`, `TakeoffSettingsForm.cs`,
`HvacRooms.cs`, `HvacLoad.cs`, `HvacPlaceUnits.cs`, `HvacRouteDraft.cs` (chỉ tách logic, mục 3).

**Python:**
- `aitools/bridge.py`: client pywin32 (`win32pipe`/`win32file`, có timeout), đọc file phiên, bắt tay.
- `aitools/cad_tools.py`: các tool, lọc bảo mật.
- Thêm vào `mcp_server.py` một khối nhỏ đăng ký tool, sửa sau cùng để khỏi đụng việc đang làm song
  song.
- Ghi `pywin32` rõ trong `requirements.txt`. File này là UTF-16; hiện pywin32 chỉ có mặt vì `mcp` kéo
  theo.

**Test:**
- `tests/BridgeCoreTests/`: console C# ngoài `cad_addin/`, link `BridgeCore.cs` và
  `BridgePipeServer.cs`. Kiểm khung thông điệp, version, args sai, hàng đợi, timeout, huỷ, ACL, và
  vòng pipe thật. Có chế độ `--fake-server` cho test hợp đồng với Python.
- `tests/test_bridge.py`: server giả bằng pywin32 chạy trong một luồng. Kiểm chọn phiên (0/1/2 phiên,
  pid chết), `busy`, `pending` rồi `cad_result` (cả khi hộp Save của `export_boq` còn mở),
  `nothing_selected` thành `ToolError` có lời nhắc chọn, `export_boq` trả `cancelled`, che chữ theo
  chế độ bảo mật, và một vòng thật với
  `BridgeCoreTests --fake-server` nếu đã build.
- Replay headless: thêm các tình huống `bridge_norm`, `bridge_ductline`, `bridge_qto`, `bridge_rooms`
  vào `tests/Scripted`, dùng lại bộ dựng tình huống và `compare.py`. Kết quả phải **giống hệt** dump
  của lệnh gốc với cùng thiết lập.
- Chạy lại toàn bộ `run-core-tests.ps1`, scripted (13 tình huống) và `NormCoreTests/Acad`, để chắc phần
  tách logic không đổi hành vi.
- **Bước thử tay cho người dùng:** gõ `HVACAIBRIDGE` trên AutoCAD rồi trên ZWCAD, sau đó chạy 5 kịch
  bản ở mục 1 trong Copilot trên bản sao bản vẽ thầu. Mỗi bước kiểm: U một lần, No không ghi gì, gõ một
  lệnh khác khi AI đang chờ, gọi tool khi chưa chọn gì (AI phải nhắc chọn), Cancel ở hộp Save của
  `export_boq`. Danh sách chi tiết, đã trừ phần tự động hoá được: `docs/MANUAL_TESTS.md` phần 1.

**Các bước và khối lượng** (session ≈ một phiên làm việc của Claude). Thứ tự đã duyệt 29/11: bước
1–5 (MVP) trước, người dùng thử tay MVP, rồi mới làm bước 6–7:

| # | Bước | Session |
|---|---|---|
| 1 | Tách logic khỏi UI cho Norm, DuctLine, QTO, kèm `ProposalConfirm`; chạy lại các test cũ | 1 |
| 2 | `BridgeCore` + `BridgePipeServer` + `BridgeCoreTests` | 1 |
| 3 | `HVACAIBRIDGE`/`HVACAIRUN`, Idle, tool đọc, log, `_Replay` | 1 |
| 4 | `propose_norm`, `propose_ductline`, `export_boq` (C# + Python) + `test_bridge.py` + replay | 1 |
| 5 | **MVP xong:** build hai bản, replay trên AutoCAD, tài liệu, người dùng thử tay | 0,5 |
| 6 | Tách Rooms/Load/Units/RouteDraft; `propose_rooms`/`loads`/`units`/`routes` + replay | 1,5 |
| 7 | Suite `bridge` cho ZWCAD (máy Admin), sửa khác biệt (**xong 30/11**) | 0,5 |

**Tiến độ:**
- **Bước 1 xong (29/11, máy PC).** Tách logic, giữ nguyên hành vi lệnh:
  - `HvacNorm.cs`: `NormOperation` (`Snapshot`, `LoadSavedMap`, `Analyze`, `SameSystems`, `Report`, `Plan`,
    `NothingToChangeMessage`, `Confirm`, `Apply`, `DrawingLayers`) và `NormSnapshot`.
  - `HvacDuctLine.cs`: `DuctLineOperation` (`CurveFilter`, `ReadCurves`, `ReadCatalog`, `DuctLayers`,
    `SelectionSummary`, `Settings`, `Plan`, `Confirm`, `Write`).
  - `HvacQuantityTakeoff.cs`: `TakeoffReader.Read(transaction, ids)` → `TakeoffReading`, `TakeoffRun`
    (`AskWorkbookPath` = hộp Save hoặc `HVACAI_TEST_WORK`, `Export`, `Report`). `TakeoffSettingsForm.cs`: phần
    đọc/ghi giá trị nhớ thành `TakeoffSettingsStore` (`Load`/`Save`). Phần kiểm tra của dialog đã nằm sẵn ở
    `TakeoffOptions.TryParse`/`TryValidate` trong core, nên không cần thêm `Validate`.
  - File mới `ProposalConfirm.cs`: `ProposalConfirm.Ask(editor, message, preview)` → `ConfirmAnswer`
    Yes/No/Esc, `ToText` cho log. `HVACAI_TEST_ANSWER` chỉ có tác dụng khi được đặt (trong TestMode); không đặt
    thì vẫn hỏi như cũ, để các tình huống scripted gõ `Yes` vẫn chạy.
  - Đã kiểm (AutoCAD 2021, accoreconsole): build 0 lỗi, 0 cảnh báo; scripted 13 tình huống 87/87, dump
    (kể cả workbook `qto`) giống hệt từng byte với bản trước khi tách; `NormCoreTests/Acad` 37/37;
    `run-core-tests.ps1` 90 519 qua; Python 82 qua. Thêm một kiểm tra tạm (không commit) chạy `HVACDUCTLINE`
    và `HVACNORM` bằng script trên bản vẽ trống, trước và sau khi tách: dump `HVACDUCTLINE` giống hệt, dòng
    lệnh giống hệt; `HVACAI_TEST_ANSWER=no` không vẽ gì, `=yes` cho đúng kết quả của `Yes` gõ tay.
    `HVACNORM` chỉ kiểm được đến dialog: với giá trị mặc định, dialog đòi tên map (sẽ ghi vào
    `%LOCALAPPDATA%\HvacAiCad\mep_maps` của người dùng), nên phần Plan/Confirm/Apply của lệnh chưa chạy
    headless (phần planner/writer vẫn có `NormCoreTests/Acad`).
  - Chưa kiểm: build ZWCAD (máy PC không có ZWCAD; máy Admin cần `dotnet build
    cad_addin\HvacAiCadAddin.Zw.csproj` và `run-zw-tests.ps1 -Suite all`).
  - Có sẵn từ trước, chưa sửa: câu hỏi Yes/No của `HVACNORM`/`HVACDUCTLINE` hiện `[Yes/No] <Yes>` hai lần trên
    AutoCAD (thông điệp đã có chữ đó, `AppendKeywordsToMessage` lại thêm lần nữa).
- **Bước 2 xong (29/11, máy PC).** Lõi cầu nối, không phụ thuộc CAD, chưa có lệnh nào dùng nó:
  - `cad_addin/src/BridgeCore.cs`: giao thức v1 (mục 2.2), các thông điệp DataContract, khung NDJSON
    (`BridgeLineReader`/`BridgeFrame`, tối đa 4 MB một dòng, dòng quá dài bị bỏ đến dấu xuống dòng kế tiếp
    rồi trả `bad_request`, kết nối vẫn dùng được), mã lỗi, bảng tool cố định (`BridgeToolSpec`: tên, loại
    Read/Command, cần vùng chọn, đọc args lượt hai `BridgeRequest<TArgs>` và kiểm tra → `bad_args` ngay khi
    nhận), `BridgeQueue` (FIFO, mỗi lúc một yêu cầu chạy, tối đa 16 chờ, giữ dòng kết quả cuối của 64 yêu
    cầu gần nhất cho `cad_result`), `BridgeHub` (hello, request → ack, cancel, hết `queue_timeout_s` → `busy`,
    `TakeNext`/`Progress`/`Succeed`/`Fail` cho bộ điều phối Idle của bước 3; mỗi yêu cầu đúng một
    result/error), log JSONL (`<ngày>.jsonl`, args giữ nguyên như client gửi, quá 64 KB thì chỉ ghi kích
    thước), file phiên (`<pid>.json`, ghi qua file tạm), `BridgePaths`.
  - `cad_addin/src/BridgePipeServer.cs`: `\\.\pipe\HvacAiCad-<pid>`, 2 instance, DACL được bảo vệ: chỉ user
    hiện tại (FullControl) và chặn NETWORK. `Start` tạo sẵn cả hai instance, nên server thứ hai cùng tên
    báo lỗi ngay. Mỗi kết nối có một luồng ghi riêng, nên luồng chính của CAD không bao giờ bị chặn khi
    ghi; client không đọc (quá 256 dòng chờ) bị ngắt. Một timer (1 s) xử lý `busy`, vì `Application.Idle`
    không chạy khi CAD đang có lệnh.
  - `tests/BridgeCoreTests/` (trong `run-core-tests.ps1`): 387 kiểm tra × 3 culture = 1 161 qua; có ACL
    (quy tắc trong `PipeSecurity` và trên pipe thật), vòng pipe thật (hello, ack/progress/result, dòng hỏng,
    UTF-8 sai, dòng 4 MB + 10 byte, 2 kết nối và kết nối thứ ba phải chờ, `busy`, huỷ từ kết nối khác, client
    bỏ đi giữa chừng mà kết quả vẫn giữ, Stop khi còn client, Start lại cùng tên), client không đọc bị ngắt.
    Chế độ `--fake-server` đã thử với một client pywin32 (hello, ack, progress, result, file phiên).
  - Đã kiểm (AutoCAD 2021): build 0 lỗi, 0 cảnh báo; `run-core-tests.ps1` 91 680 qua (10 project); Python 82
    qua; scripted 13 tình huống 87/87 (accoreconsole 2021).
  - Lựa chọn khi kế hoạch chưa nói rõ: trả lời bắt tay có `type:"hello"`; `privacy` là bắt buộc trong
    request (thiếu → `bad_request`); trường phong bì sai → `bad_request`, args sai → `bad_args`; hàng đầy →
    `busy` ngay; `cancel` một yêu cầu đang chạy hoặc không có thì không trả lời gì (yêu cầu đang chạy vẫn tự
    trả kết quả của nó); `cancel` yêu cầu còn chờ thì `error cancelled` đến kết nối đã gửi yêu cầu đó.
    `DataContractJsonSerializer` không chạy hàm khởi tạo lẫn giá trị khởi đầu của trường, và đọc `"args":[1]`
    thành đối tượng rỗng: lõi từ chối args không phải đối tượng; kiểu args nào có giá trị mặc định phải đặt
    chúng trong `[OnDeserializing]` (xem `SlowArgs` trong test).
  - Để bước 3: lệnh `HVACAIBRIDGE`/`HVACAIRUN`, bộ điều phối Idle, kiểm tra `nothing_selected`/`no_document`/
    `document_changed`, tool đọc và `cad_result`, ghi/xoá file phiên khi Start/Stop, `autostart`, `_Replay`.
    Hàm `hello` của add-in chạy trên luồng pipe, nên tên bản vẽ phải được lưu sẵn từ luồng chính.
  - Chưa kiểm: build ZWCAD (máy PC không có ZWCAD). Lõi chỉ dùng .NET 4.8 (`System.IO.Pipes`,
    `System.Security.AccessControl`), không có `#if ZWCAD`; hai file mới tự vào bản ZWCAD qua `ZwMap.targets`.
- **Bước 3 xong (29/11, máy PC).** Lệnh và bộ điều phối, chưa có tool đề xuất nào:
  - File mới `cad_addin/src/HvacAiBridge.cs`: lệnh `HVACAIBRIDGE` `[Start/Stop/Status/Autostart]` (Start mở pipe, ghi
    file phiên, móc bộ điều phối; Stop gỡ cả ba và xoá file phiên; `QuitWillStart` và `Terminate` cũng Stop), lệnh ẩn
    `HVACAIRUN` (`UsePickSet | NoHistory`), `HvacAiExtension : IExtensionApplication` (autostart, mặc định tắt, lưu ở
    `%APPDATA%\HvacAiCadAddin\HVACAIBRIDGE.settings`; TestMode không đọc/ghi file này), bộ điều phối, tool đọc.
  - `BridgeCore.cs` thêm phần không phụ thuộc CAD: `BridgeToolKind.Immediate`, `BridgeQueue.Lookup`, bảng tool
    `BridgeTools.CreateTable` (`cad_drawing_info`, `cad_selection`, `cad_tagged`, `cad_result`), `BridgeChecks`
    (`no_document` → `document_changed` → `nothing_selected`, so tên file không phân biệt hoa thường), `BridgeExecution`
    (mỗi yêu cầu kết thúc đúng một lần), `BridgeReplay`, `BridgeJsonWriter`, mô hình và JSON của tool đọc, `BridgeSettings`,
    `BridgePaths.Home` (biến `HVACAI_BRIDGE_HOME` thay `%LOCALAPPDATA%\HvacAiCad`, dùng cho test).
  - Tool đọc: `cad_drawing_info` (CAD, version, tên bản vẽ, `INSUNITS`, `EXTMIN/EXTMAX`, layer với số đối tượng
    model space và khoá/tắt/đóng băng, số đối tượng theo app `HVACAI_*`); `cad_selection` (số theo loại DXF và layer,
    bbox, `source`; `snapshot=true` ghi `selection.dxf` bằng `NormExchange.WriteSnapshot` và `handles.json` (handle
    snapshot → handle bản vẽ) vào `work\bridge\<id>\`, trả đường dẫn đầy đủ vì chỉ Python cục bộ đọc); `cad_tagged`
    (`kind` + `region` [x1,y1,x2,y2] lọc theo tâm extents + `limit` mặc định 2000; mỗi app quen được đọc thành
    `room`/`load`/`unit`/`odu`/`riser`/`draft`, `HVACAI_PIPE`/`_DUCT` để nguyên trong `xdata`; nhãn phòng bị bỏ).
  - Đã kiểm (AutoCAD 2021): build 0 lỗi, 0 cảnh báo; `BridgeCoreTests` 553 × 3 = 1 659 qua (thêm `ReadToolTests.cs`);
    `run-core-tests.ps1` 92 178 qua (10 project); Python 82 qua; scripted 13 tình huống 87/87; mới
    `tests/BridgeCoreTests/Acad/run-replay.ps1` 128/128 qua trên bản sao `MEP_DWT_3.dwg`: `_Replay` với pickfirst
    trống và có 2 đối tượng (qua `sssetfirst`), mọi mã lỗi kiểm tra trước khi chạy, `test_confirm` qua đường lệnh với
    `HVACAI_TEST_ANSWER=no`, log JSONL; rồi `_Serve` với một client pipe thật (Python thư viện chuẩn): hello, tool đọc,
    `test_confirm` (`yes`), `cad_result`, dòng hỏng, file phiên có lúc chạy và bị xoá sau Stop. Không có gì ghi vào
    `%LOCALAPPDATA%`/`%APPDATA%` của người dùng.
  - Lựa chọn khi kế hoạch chưa nói rõ:
    - Idle chỉ chạy sau khi CAD xử lý thông điệp cửa sổ, nên thêm một timer WinForms 250 ms trên luồng chính gọi cùng hàm
      điều phối (cùng điều kiện CMDACTIVE = 0 và `IsQuiescent`); không có nó, yêu cầu đến lúc người dùng không động chuột
      sẽ phải chờ.
    - `cad_result` là tool loại `Immediate`: hub trả lời ngay trên luồng pipe (`ack` vị trí 0 rồi `result`), không vào
      hàng, không cần document, để đọc được kết quả khi một yêu cầu khác đang chờ Yes/No. Kết quả của chính
      `cad_result` không được giữ (để không đẩy 64 kết quả thật ra ngoài), nhưng vẫn ghi log. `cad_sessions` để phía
      Python (chỉ đọc file phiên + `hello`).
    - Vùng chọn: `SelectImplied` trước, nếu không có thì bản sao từ `ImpliedSelectionChanged`; kết quả `cad_selection` ghi
      `source` (`pickfirst` / `implied_cache`) để biết khi thử tay cách nào chạy được trong Idle.
    - Chưa có tool lệnh thật ở bước 3, nên thêm `test_confirm` **chỉ trong TestMode** (hỏi Yes/No, không đổi bản vẽ) để
      kiểm đường `HVACAIRUN`. Bảng tool thật chỉ có 4 tool đọc.
    - `_Replay` và `_Serve` là lựa chọn ẩn, chỉ có khi `HVACAI_TEST=1`. `_Serve <giây>` (không có trong kế hoạch) chạy
      yêu cầu của bridge thật ngay trong lệnh, vì accoreconsole không có vòng Idle; nhờ đó kiểm được pipe thật với
      client thật. `HVACAIBRIDGE` có `UsePickSet` để replay đọc được pickfirst; gõ nó khi đang chọn thì vùng chọn bị bỏ
      sau lệnh (như mọi lệnh `UsePickSet`).
    - Bảo mật phía add-in: `numbers_only` bỏ tên bản vẽ, tên block, tên phòng/tầng/riser và chuỗi xdata (handle 1005
      giữ); tên layer vẫn gửi như tool Phase 1. `normal`/`redact` gửi chữ, Python che theo `redact`.
    - JSON kết quả của tool đọc dựng bằng `BridgeJsonWriter` (gọn, số theo invariant culture, NaN → null); thông điệp
      giao thức vẫn là DataContract.
    - `addin_version` = `build <giờ ghi DLL, UTC>` (add-in không có số phiên bản assembly).
  - Chưa kiểm (chỉ thử tay được): đường Idle/timer trong AutoCAD thật, `SelectImplied` ngoài lệnh và bản sao
    `ImpliedSelectionChanged`, `SendStringToExecute("_.HVACAIRUN ")` và hạn 5 s, autostart, `QuitWillStart`. Build ZWCAD và
    mọi API trên ZWCAD (máy Admin); chưa thêm mục test `tests/Zw` (thuộc bước 7, suite `bridge`).
  - Để bước 4: `propose_norm`, `propose_ductline`, `export_boq` (C# `BridgeHandlers.cs` + Python `aitools/bridge.py`,
    `aitools/cad_tools.py`), `test_bridge.py`, các tình huống replay trong `tests/Scripted`. Client Python nên tôn trọng
    `HVACAI_BRIDGE_HOME` như add-in.
- **Bước 4 xong (29/11, máy PC).** Ba tool MVP (C# + Python) và các tool MCP cho Copilot:
  - File mới `cad_addin/src/BridgeHandlers.cs`: `apply_norm`, `propose_ductline`, `export_boq` chạy trong `HVACAIRUN` (một
    lệnh, một nhóm Undo), gọi đúng các lớp của bước 1. Thiết lập = giá trị nhớ của lệnh (`NormSettingsStore`,
    `DuctLineSettingsStore`, `TakeoffSettingsStore`; trong TestMode là mặc định) rồi đè các trường AI truyền; không gọi
    `Save()`, không hiện dialog. `propose_ductline`: đọc template và kiểm `default_layer` **trước** khi hỏi điểm gốc (args sai
    không bắt người dùng bấm điểm), chọn layer như dialog (layer nhớ, rồi `EIA_1 SUPPLY AIR`, rồi layer đầu), `progress
    waiting_user_pick` → `GetPoint` (Esc → `answer:"esc"`) → `Plan` (không được → `failed` kèm lý do) → `waiting_yes_no` →
    Writer. `export_boq`: đọc + tổng hợp trước (không có dòng nào → `nothing_to_do`, không hiện hộp Save), `waiting_save_dialog`
    → `TakeoffRun.AskWorkbookPath` (hộp Save của CAD, tên gợi ý `file_name` + `.xml`) → Cancel = `answer:"cancelled"`; lỗi ghi
    file → `failed` kèm lời nhắc đóng Excel. `apply_norm`: đọc `snapshot.json`/`handles.json`/`norm.json` trong
    `work\bridge\<id>\`, từ chối snapshot của bản vẽ hoặc phiên CAD khác (`document_changed`), rồi Plan → preview màu →
    Yes/No → nạp layer template → `NormWriter`. Kết quả: `answer`, thiết lập đã dùng, số đếm `planned`/`written`, các dòng
    lỗi đầu, `messages` (20 dòng cuối của dòng lệnh), `undo:"U once"`.
  - `BridgeCore.cs`: các kiểu args (`BridgeApplyNormArgs`, `BridgeDuctLineArgs`, `BridgeBoqArgs` ...), kiểm tra hình dạng
    (`BridgeProposalArgs`) và móc `BridgeArgChecks` để add-in kiểm thêm bằng core của nó (cỡ ống gió, `TakeoffOptions`): mọi
    args sai bị trả `bad_args` **trước khi** vào hàng. `BridgeSnapshotMeta` (`snapshot.json`: bản vẽ, pid), `BridgePaths.SnapshotFolder`
    / `IsFolderId` (id kiểu `..` không thành thư mục). `BridgePaths.Home` trong TestMode khi không có `HVACAI_BRIDGE_HOME` là
    `<HVACAI_TEST_WORK>\bridge-home`, nên các suite scripted (AutoCAD và ZWCAD) không ghi vào `%LOCALAPPDATA%` của người dùng.
    `cad_selection(snapshot=true)` ghi thêm `snapshot.json`. `_Replay` nhận tên file trả lời không có thư mục (ghi vào
    `HVACAI_TEST_WORK`).
  - Python: `aitools/bridge.py` (client pywin32: đọc file phiên, bỏ pid chết, `hello` kiểm version, mỗi lần gọi một kết
    nối, đọc có timeout bằng `PeekNamedPipe`, hết `queue_timeout_s + user_timeout_s + 2 s` → `pending`; log
    `<work>\bridge.jsonl`; tôn trọng `HVACAI_BRIDGE_HOME`), `aitools/cad_tools.py` (8 tool, lọc bảo mật, lời nhắc tiếng
    Việt cho `nothing_selected`, hai phiên, `busy`...), `mcp_server.py` (`@cad_tool`: tool đọc `readOnlyHint`, ba tool đề
    xuất `destructiveHint`; INSTRUCTIONS và prompt `hvac_assistant` có luồng cầu nối), `aitools/schemas.py`, `aitools/config.py`
    (`bridge_queue_timeout_s` 120, `bridge_user_timeout_s` 240), `requirements.txt` có `pywin32==312`.
  - `propose_norm` (Python) = `cad_selection(snapshot=true)` → `mep_normalize.run_request` trong MCP server trên thư mục
    snapshot (CAD không bị treo khi Python chạy) với map đã lưu (`map_name`), hoặc `layer_map` (lưu dưới `map_name` vào
    `<work>\..\mep_maps`), hoặc không có map → `status:"needs_map"` cùng `proposal`, `system_codes`, `saved_maps` (không gửi gì
    sang CAD); `dry_run` chỉ phân tích → `apply_norm` (kèm `expect_drawing`).
  - Đã kiểm (AutoCAD 2021): build 0 lỗi, 0 cảnh báo; `BridgeCoreTests` 640 × 3 = 1 920 qua (thêm `ProposalArgsTests.cs`;
    `--fake-server` thêm `cad_result` thật); `run-core-tests.ps1` 92 439 qua; Python 99 qua (thêm `tests/test_bridge.py`, 17 test:
    CAD giả bằng pywin32 trong một luồng, và `BridgeCoreTests --fake-server` thật: chọn phiên 0/1/2, pid chết, version khác,
    `nothing_selected` thành lời nhắc, `export_boq` saved/cancelled, `pending` rồi `cad_result` khi hộp Save còn mở, che chữ,
    luồng `propose_norm` needs_map/lưu map/apply, `busy`, tool MCP trong tiến trình; vòng stdio có `cad_sessions`);
    `run-replay.ps1` 208/208 (4 phiên accoreconsole: replay trống/có chọn, đề xuất (`propose_ductline` vẽ thật sau điểm gõ
    trong script, `export_boq` ghi workbook có hệ số 1,05), Cancel hộp Save, rồi `_Serve` với client là chính các hàm tool MCP:
    `propose_norm` không map → needs_map, có map → ống WS được gắn tag, ống CHWS sang `EIA_1 CHWS DN50`, `export_boq` ra dòng
    thép và dòng "WS - ... PPR"); scripted 16 tình huống 106/106 (thêm `ductline`, `bridge_ductline`, `bridge_qto`: dump của
    cầu nối giống hệt dump của `HVACDUCTLINE`/`HVACQTO` với cùng thiết lập, workbook giống từng dòng; `compare.py` thêm
    `same_as` và `reply_checks`). Không có gì ghi vào `%APPDATA%`/`%LOCALAPPDATA%` của người dùng.
  - Lựa chọn khi kế hoạch chưa nói rõ:
    - Tool add-in của chuẩn hoá tên là `apply_norm` (như mục 3 "→ apply_norm"); `propose_norm` chỉ có phía Python.
      `apply_norm` không đòi pickfirst (làm trên snapshot đã chụp từ vùng chọn); `propose_norm` vẫn bị từ chối
      `nothing_selected` vì bước đầu là `cad_selection`.
    - Không có tình huống `bridge_norm` trong `tests/Scripted`: `HVACNORM` chưa chạy được bằng script (dialog đòi tên map, xem
      bước 1) nên không có dump lệnh gốc để so, và Python phải chạy giữa hai yêu cầu. Luồng đầy đủ của `propose_norm` được
      kiểm trong `run-replay.ps1` (run 4) với client là hàm tool thật.
    - `user_timeout_s` mặc định 240 s (không phải 600) để Copilot ít bị ngắt; quá hạn → `pending` + `cad_result(id)`.
    - `export_boq` ở `numbers_only` không gửi đường dẫn; Python bỏ thư mục ở `redact`/`numbers_only` (chỉ tên file).
    - `nothing_to_do` của `export_boq` không tính 4 dòng dải tôn luôn có; `duct_bands` chỉ đếm dải có diện tích.
  - Chưa kiểm (chỉ thử tay được): đường Idle → `HVACAIRUN` với Copilot thật, hộp Save thật (kể cả hỏi ghi đè), bấm điểm bằng
    chuột, preview transient, câu hỏi Yes/No mà người dùng trả lời, thời gian chờ tối đa của Copilot. Build ZWCAD và mọi
    phần trên ZWCAD (máy Admin): `ductline`, `bridge_ductline`, `bridge_qto` sẽ chạy trong `run-zw-tests.ps1 -Suite scripted`.
  - Để bước 5: build hai bản (máy Admin), người dùng thử tay MVP qua Copilot, tài liệu.
- **Bước 5 xong phần máy PC (29/11): MVP xong**, trừ ZWCAD và thử tay.
  - Build AutoCAD 2021 (`-t:Rebuild`): 0 lỗi, 0 cảnh báo. Không thêm API CAD nào ở bước này, nên bản ZWCAD không có gì mới
    phải đổi; **build ZWCAD chưa làm** (máy PC không có `D:\ZWCAD`), để máy Admin (`docs/MANUAL_TESTS.md` T31).
  - Chạy lại toàn bộ (AutoCAD 2021): `run-core-tests.ps1` 92 439 qua (10 project); Python 99 qua; scripted 16 tình huống
    106/106; `run-replay.ps1` 208/208; `NormCoreTests/Acad` 37/37.
  - Mới: `tests/BridgeCoreTests/Acad/run-e2e-real.ps1 -Drawings <thư mục bản vẽ thầu>` + `bridge_e2e_real.py`: thay cho phần
    lớn danh sách thử tay, chạy **như Copilot**: `mcp_server.py` qua stdio với client của gói `mcp`, gọi đúng các tool MCP,
    trong khi accoreconsole 2021 phục vụ cầu nối (`HVACAIBRIDGE _Serve`, mỗi vùng chọn một `_Serve`) trên **bản sao** M-1-07~10
    và M-4-12~14 (bản vẽ không vào repo). 4 phiên (`HVACAI_TEST_ANSWER` yes / no / cancel / yes), 103 kiểm tra qua, chạy hai lần
    cho cùng kết quả. Nội dung: 1 phiên; 2 phiên (thêm một `BridgeCoreTests --fake-server`) → tool thiếu `session` bị từ chối,
    liệt kê cả hai; chưa chọn gì → `nothing_selected` thành lời nhắc tiếng Việt (`export_boq`, `cad_selection`); chọn cả model
    space (1 198 đối tượng) → `propose_norm` không map → `needs_map` (3 layer → WW), bản vẽ không đổi; `mep_map` trên bản DXF
    của bản sao → đề xuất → lưu map; `propose_norm(map_name)` Yes: 155 gắn tag, 111 đưa về ByLayer, 32 xoá trùng, 17 cắt, 0
    thiếu; `export_boq` 1,05 → saved (10 thiết bị, 4 thép, 5 ống khác; workbook có "WW - ..." và nhóm "Ống cấp thoát nước và ống
    khác"); script gõ `U` rồi giữ CAD bận 12 s (vòng LISP) → yêu cầu lúc đó `busy` sau 3 s; sau U không còn tag, số đối tượng mọi
    layer như trước; `propose_norm` No → không đổi gì; `export_boq` Cancel → `cancelled`, không có file; M-4-12: `propose_norm` với
    `layer_map` EA/SA → Yes, rồi một mạng EA (chọn sẵn từ DXF bằng `prepare`, chọn trong CAD bằng bộ lọc LISP theo bbox) →
    `propose_ductline`: dấu nhắc bấm điểm được trả bằng một biểu thức LISP chờ 20 s rồi trả đầu quạt, nên tool (user timeout 3 s)
    trả `pending`, `cad_result` báo `running` rồi kết quả cuối: Yes, 4/4 tuyến, 9 ống, 4 phụ kiện, 3 tap, 0 tuyến lỗi; rồi
    `export_boq` có 11 dòng ống gió theo cỡ; log CAD (`apply_norm` yes/no, `propose_ductline` yes, `export_boq`
    saved/cancelled/`nothing_selected`, `busy`) và `bridge.jsonl` của Python (`pending`, `nothing_selected`, `busy`); không còn
    file phiên; không có gì ghi vào `%LOCALAPPDATA%\HvacAiCad` / `%APPDATA%\HvacAiCadAddin` (so danh sách trước/sau).
  - Không tìm thấy lỗi nào của bước 1–4 trong lúc chạy, nên không có commit sửa lỗi.
  - Tài liệu: `docs/AI_BRIDGE_GUIDE.md` (hướng dẫn tiếng Việt: cài đặt, luồng và câu hỏi mẫu, log, xử lý sự cố) và
    `docs/MANUAL_TESTS.md` (danh sách thử tay còn nợ của mọi lệnh từ `HVACPIPESIZE`, phần 1 là MVP qua Copilot).
  - Còn thử tay (không tự động được): preview trên màn hình, câu Yes/No do người trả lời, hộp Save thật (kể cả hỏi ghi đè, file
    đang mở trong Excel), bấm điểm bằng chuột/osnap, Esc thật, đường Idle/timer + `SendStringToExecute("_.HVACAIRUN ")` trong
    acad.exe, lệnh gõ chen (hạn 5 s), autostart, giao diện và giới hạn thời gian của Copilot, toàn bộ phần ZWCAD.
  - Để bước 6 (sau khi người dùng thử MVP): tách Rooms/Load/Units/RouteDraft (`RoomsOperation`, `LoadOperation`,
    `UnitOperation`, `RouteDraftOperation`), tool `propose_rooms` / `propose_loads` / `propose_units` / `propose_routes` + replay.
    Bước 7: suite `bridge` cho ZWCAD trên máy Admin.
- **Bước 6 xong phần máy PC (30/11).** Người dùng nói "làm tiếp bước 6" ngày 30/11, **biết là chưa thử tay MVP** (kế hoạch
  ghi "sau khi người dùng thử MVP"; người dùng chọn làm trước). Phần thử tay MVP (T1–T10) vẫn còn nợ.
  - Tách logic, giữ nguyên hành vi lệnh: `RoomsOperation` (`HvacRooms.cs`: `FindRooms`, `UsableRooms`, `Confirm`, `Write`,
    `SelectionAreaPoints`, `EarlierRoomEntities`, `ReplaceBox`), `LoadOperation` (`HvacLoad.cs`: `ReadRooms`, `LabelCandidates`,
    `RunPython`, `Checked`, `Write` = `LoadWriter` + CSV, `CsvPath`), `UnitOperation` (`HvacPlaceUnits.cs`: `ReadRooms`,
    `AllRoomPolylines`, `DefaultPlans` = lựa chọn của dialog khi bấm OK ngay, `Place`, `Confirm`, `Write`), `RouteDraftOperation`
    (`HvacRouteDraft.cs`: `ReadUnits`, `PickTarget`, `NearestShaft`, `Build`, `Confirm`, `Write`). Câu Yes/No của bốn lệnh nay qua
    `ProposalConfirm` (cùng câu hỏi, cùng từ khoá). Kiểm: viết trước 4 tình huống scripted cho lệnh gốc (`rooms`, `load`, `units`,
    `routedraft`, bản vẽ dựng từ `Database` trống), chạy trên mã **trước khi tách** lấy dump gốc, rồi tách: 24 dump (cả 16 tình
    huống cũ và workbook `qto`) **giống từng byte**, chỉ khác đường dẫn thư mục work trong `bridge_qto.responses.jsonl`.
  - Tool add-in (`BridgeHandlers.cs`, chạy trong `HVACAIRUN`, mỗi tool một nhóm Undo): `apply_rooms` và `apply_loads` (tool
    snapshot như `apply_norm`, không cần pickfirst, từ chối snapshot của phiên/bản vẽ khác: `document_changed` nêu đúng tool
    Python cần gọi lại), `propose_units` và `propose_routes` (cần pickfirst). Args kiểm trước khi vào hàng (`BridgeProposalArgs`
    + móc `BridgeArgChecks.Units/Routes`); mọi trường đều nullable nên không cần `[OnDeserializing]`.
  - Python (`aitools/cad_tools.py`, 4 tool MCP mới, tổng 21): `propose_rooms` = `cad_selection(snapshot=true)` → `arch_rooms.run_request`
    trong MCP server → `apply_rooms`; `propose_loads` = snapshot → đọc đường bao `HVAC-ROOM` (xdata `HVACAI_ROOM`) trong DXF
    bằng ezdxf, handle bản vẽ từ `handles.json` → `heat_load.calculate` trong MCP server → `loads.json` (+ `handles`) → `apply_loads`;
    `propose_units`, `propose_routes` gửi thẳng sang add-in.
  - Lựa chọn khi kế hoạch chưa nói rõ:
    - **Giá trị nhớ cho phần Python:** `cad_selection(snapshot=true)` ghi thêm `defaults.json` (file cục bộ, không gửi AI): giá trị
      nhớ của dialog `HVACROOMS` (layer tường đã tick, khoảng hở, diện tích/bề rộng nhỏ nhất, cỡ chữ) và hệ số an toàn của `HVACLOAD`,
      cùng danh sách layer của vùng chọn (đếm cả trong block, `RoomsExchange.CollectLayers`) và layer gợi ý theo đúng quy tắc
      dialog. Nhờ đó "giá trị nền = `Store.Load()`" giữ được cho cả phần chạy trong MCP server. `snapshot.json` có thêm `box`
      (bbox vùng chọn) để `apply_rooms` thay phòng cũ trong vùng đó.
    - `propose_rooms` không có `wall_layers` → `status: needs_wall_layers` (giống `needs_map`): danh sách layer + gợi ý, không gửi
      gì sang CAD; layer truyền vào phải có trong vùng chọn (không phân biệt hoa thường, trả tên chính xác). `region` của
      `arch_rooms` là `null` (cả vùng chọn), vì pickfirst không giữ khung window/crossing.
    - Tên phòng cần cho phân loại tải nên Python đọc từ snapshot DXF (cục bộ, như `propose_norm` đọc chữ), không qua
      `cad_tagged` (ở `numbers_only` add-in bỏ tên). Kết quả trả AI vẫn lọc theo chế độ bảo mật.
    - `w_per_m2` sửa bảng **chỉ cho lần gọi đó** (bản sao trong bộ nhớ; `heat_load_table.json` không đổi, không có "lưu bảng" như
      dialog). Tool luôn kèm `table_is_placeholder` và lời nhắc W/m² là giá trị tạm.
    - `apply_loads` thay dialog của `HVACLOAD` bằng bảng trên dòng lệnh + preview "loại kW" + Yes/No (kế hoạch: "bảng tóm tắt trên
      dòng lệnh → Yes"); phòng bị xoá/đổi từ lúc chụp bị bỏ và đếm `missing`.
    - `propose_units`: `max_kw` → chỉ số lớn nhất có kW ≤ `max_kw`; phòng không có tải bị bỏ qua và liệt kê (`rooms_without_load`),
      như dialog để chúng không tick; không chọn được phòng nào thì `nothing_to_do` (không lấy mọi phòng như lệnh gốc khi vùng chọn
      không có phòng: cầu nối chỉ dùng vùng chọn).
    - `propose_routes`: `target` = `pick` (mặc định, dấu nhắc của lệnh có `[Shaft]`, `progress waiting_user_pick`) / `shaft` (tâm hộp
      kỹ thuật gần nhất; không có → `failed` khuyên chạy `propose_rooms`) / `point` + `point`; `drain_target` / `power_target` cùng
      dạng, mặc định trùng `target` (cầu nối không dùng tuỳ chọn "đích riêng" nhớ trong dialog). Kết quả có `ports_note` / 
      `ports_assumption`: vị trí cổng cassette là giả định.
    - `cad_selection` bỏ các id đã bị xoá khỏi pickfirst (một đề xuất trước đó có thể đã xoá/cắt đối tượng).
  - Test: `BridgeCoreTests` 708 × 3 = 2 124 (thêm `Step6ArgsTests.cs`); `run-core-tests.ps1` 92 643 qua; Python 105 qua (thêm 6 test
    `Step6Tests` trong `test_bridge.py`: nothing_selected cho 4 tool, needs_wall_layers → apply, không tìm được phòng, tải với giá
    trị nhớ / `w_per_m2` / `type_overrides` / bảng không đổi, không có phòng, args của units/routes); scripted 24 tình huống
    155/155 (AutoCAD 2021 accoreconsole; thêm `rooms`, `load`, `units`, `routedraft` và `bridge_rooms`, `bridge_loads` (`_Serve` +
    `tests/Scripted/bridge_client.py` gọi tool MCP thật), `bridge_units`, `bridge_routes` (`_Replay`): dump của cầu nối giống hệt
    dump lệnh gốc); `run-replay.ps1` 254/254; `NormCoreTests/Acad` 37/37; `run-e2e-real.ps1` 141/141 (thêm run `rooms_chain` trên bản
    sao `CAD\P-KT_dieu chinh_2.11.dwg`, mặt bằng tầng 9, layer tường do test chọn vì chưa có lựa chọn nào của người dùng được ghi
    lại: aH-Wall, Cot, VACH KINH, A-Tuong, Net cat, A-Netthay → 8 phòng + 2 hộp kỹ thuật, tải 9,08 kW (bảng tạm), 8 dàn, 30 polyline
    tuyến nháp về hộp kỹ thuật, `U` một lần chỉ mất tuyến nháp). Không có gì ghi vào `%APPDATA%`/`%LOCALAPPDATA%` của người dùng.
  - Hai CAD: không thêm API CAD mới (mọi API đã dùng trong các lệnh cũ), không có `#if ZWCAD`; file mới tự vào bản ZWCAD qua
    `ZwMap.targets`. `run-zw-tests.ps1` đã được sửa theo (settings Python, client của `bridge_rooms`/`bridge_loads`) nhưng **chưa chạy
    trên ZWCAD**; build ZWCAD chưa làm (máy PC không có ZWCAD): `docs/MANUAL_TESTS.md` T31, T40.
  - Còn thử tay: T35–T39 (`docs/MANUAL_TESTS.md` phần 1b), sau T1–T10.
- **Bước 7 xong 30/11 (máy `Admin`, AutoCAD 2023 + ZWCAD 2026).** Không cần shim `#if ZWCAD` nào trong `cad_addin/src`.
  - Build: cả hai bản 0 lỗi, 0 cảnh báo. `run-core-tests.ps1` 92 643 qua, Python 105 qua (không đổi).
  - `run-zw-tests.ps1 -Suite all`: **1 077 qua, 0 lỗi** (smoke 16, duct 516, unit 28, oduriser 33, norm 37, scripted 146 + 9 lỗi
    đã biết của `stretch_*`, bridge 301). Cả 24 tình huống scripted chạy trên ZWCAD, gồm 16 cái chưa từng chạy
    (`HVACROOMS`/`HVACLOAD` gọi `python.exe` riêng, `bridge_rooms`/`bridge_loads` với pipe thật trong ZWCAD).
  - **Suite `bridge`** (`-Suite bridge`, cũng nằm trong `all`): bản sinh đôi ZWCAD của `run-replay.ps1`. Cùng file yêu cầu, cùng
    đối tượng/lựa chọn (`BridgeScripts.ps1`, dùng chung với `run-replay.ps1`), cùng `bridge_acad_check.py --cad ZWCAD`. Mỗi lần chạy là
    một phiên ZWCAD riêng trên bản chép của bản vẽ trống `bridge_work.dwg` (`HVACZWMAKEBLANK`; không mở template vì hộp "Missing SHX
    Files"): `replay`, `proposals`, `cancel`, `serve` (client pipe thật: thư viện chuẩn rồi hàm tool MCP thật, gồm `propose_norm`,
    `propose_rooms`, `propose_loads`, `propose_units`) và hai lần chạy **trực tiếp** (`live-units`, `live-boq`): script bật cầu nối
    rồi **kết thúc**, ZWCAD rảnh (`CMDACTIVE` 0), client pipe gọi tool. Kết quả 301/301; `run-replay.ps1` trên AutoCAD 2023 254/254.
  - **Rủi ro đã kiểm trên ZWCAD:** `SendStringToExecute("_.HVACAIRUN ")` chạy `HVACAIRUN` sau khoảng 0,02 s (hạn 5 s không bao giờ
    gần), lỗi "bỏ dấu xuống dòng đầu" không ảnh hưởng vì cầu nối chỉ gửi khi `CMDACTIVE` = 0 và chuỗi không có dấu xuống dòng;
    bộ điều phối `Idle` + timer 250 ms trả lời tool đọc trong 0,1–0,2 s (không tách được Idle với timer); pipe với ACL người
    dùng hiện tại và file phiên (`cad` = ZWCAD, xoá khi Stop) chạy trong tiến trình ZWCAD; `LockDocument` quanh tool đọc; `SelectImplied`
    ngoài lệnh (nguồn `pickfirst`, bộ chọn còn nguyên sau một tool lệnh); Yes/No qua `HVACAI_TEST_ANSWER`; hộp Save của `export_boq`
    (chế độ test: `saved` và `cancelled`); `propose_units` đặt dàn lạnh, `export_boq` ghi workbook.
  - **Khác biệt tìm thấy:** (1) đặt xdata cho entity **trước** `AppendEntity` trong database phụ báo `eRegappIdNotFound` trên ZWCAD
    (lỗi nằm ở trình dựng tình huống của test, đã sửa: đặt sau khi append; code production đã làm đúng thế); (2) trên ZWCAD, ba MTEXT
    nhãn phòng do trình dựng tạo có thêm bản ghi xdata `ACAD` rỗng sau khi lưu/mở DWG (6 tình huống, so hai CAD: ghi `KNOWN`, nguyên
    nhân suy ra, add-in chỉ đọc `HVACAI_*`); (3) sau khi một phiên ZWCAD của test bị dừng (suite `norm` không tự thoát), phiên kế
    tiếp hiện hộp "ZWCAD Crashed in your last running ..." và đứng đến hết hạn: runner nay tự bấm "No" (không gửi gì, không tick
    "Remember"), chạy `norm` cuối cùng trong `-Suite all` và thử lại một lần phiên bị quá hạn; (4) runner build add-in vào
    `%TEMP%\HvacAiZwTests\build\addin` (không còn bị khoá bởi ZWCAD đang tự nạp).
  - So hai CAD (`run-acad-scripted.ps1 -ZwDump`): AutoCAD 2023 155/155; dump hai CAD giống nhau (0,01 mm) ở 14 tình huống, 4 `stretch_*`
    khác (đã biết), 6 tình huống khác nhau chỉ ở bản ghi `ACAD` nói trên.
  - Còn cần người dùng thử tay trên ZWCAD: hộp Save thật, preview, pick bằng chuột (`propose_ductline`), lệnh gõ chen giữa yêu cầu
    và `HVACAIRUN`, autostart, Copilot (`docs/MANUAL_TESTS.md` T32, T40).

**Tổng: khoảng 6,5 session**, trong đó MVP (bước 1–5) là 4,5. Con số này lớn hơn ước tính "2 session"
trước đây, vì phạm vi nay gồm 7 tool đề xuất, phần tách logic và test trên hai CAD.

**Rủi ro:**
- **Copilot có thể ngắt tool call** khi người dùng chờ lâu trước khi bấm Yes. Đã có `pending` +
  `cad_result`. Cần đo thời gian chờ tối đa thật của VS Code.
- `.vscode/mcp.json` không có server nào: người dùng xoá mục `hvac-cad` ở commit `97a8807` (30/11), **quyết định có
  chủ ý** (thư mục repo là `AI_CAD` trên cả hai máy; server MCP của Claude Code lấy từ `.mcp.json`). Không thêm lại
  (lần thêm lại nhầm `5c701e2` đã hoàn tác ở `42b18b7`).
- `SendStringToExecute` trên ZWCAD khi dùng thật chưa được kiểm.
- Yêu cầu bắt đầu lúc người dùng gõ chen vào có thể chạy giữa chừng; khi đó add-in trả `failed` và
  ghi log.
- Python chạy lâu (tối đa 300 s) trong `HVACAIRUN` làm treo CAD như các lệnh hiện tại. Với rooms và
  norm, Python chạy trong MCP server **trước khi** vào CAD, nên CAD không bị treo.
- Copilot Free bị giới hạn lượt dùng và có thể không đọc được ảnh.

## 8. Quyết định 29/11

Người dùng duyệt kế hoạch ngày 29/11/2026 và trả lời 5 câu hỏi đã mở:

| # | Câu hỏi | Quyết định của người dùng | Chỗ đã sửa |
|---|---|---|---|
| 1 | MVP trước hay cả 7 tool một lượt? | **"Làm lần lượt"**: MVP trước (cầu nối + `propose_norm`, `propose_ductline`, `export_boq`, bước 1–5), rồi phòng → tải → dàn lạnh → tuyến (bước 6–7) | Đầu file, bảng các bước (mục 7) |
| 2 | Cầu nối tự bật hay gõ tay? | **Gõ tay `HVACAIBRIDGE`.** `autostart` là tuỳ chọn, mặc định tắt (như đề xuất) | Mục 2.4 |
| 3 | File BOQ tự lưu hay hộp Save? | **Hiện hộp Save trong CAD mỗi lần** (không theo đề xuất tự lưu vào `%LOCALAPPDATA%\HvacAiCad\work\boq\`). Cancel trả `answer:"cancelled"` | Mục 1 (kịch bản 4), 2.2, bảng tool và "Luồng `export_boq`" (mục 3), mục 5, test |
| 4 | Chưa chọn gì: CAD nhắc chọn hay tool từ chối? | **Tool từ chối, AI nhắc người dùng chọn trước** (không theo đề xuất CAD nhắc chọn). Lỗi `nothing_selected` → `ToolError` có lời dặn | Mục 1 (kịch bản 6), 2.2, 2.3, mục 3 ("Những gì vẫn tương tác"), test |
| 5 | Thiết lập AI truyền có lưu thành giá trị nhớ của dialog? | **Không** (như đề xuất). Cầu nối không gọi `Save()` | Mục 3 ("Chạy lệnh có dialog") |
