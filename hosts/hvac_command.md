---
description: Bắt đầu làm việc với bản vẽ qua server hvac-cad (hỏi bước đầu, theo hướng dẫn trong CLAUDE.md)
---
Bắt đầu phiên làm việc HVAC theo đúng hướng dẫn trong CLAUDE.md của thư mục này.

1. Gọi `get_privacy_mode`, rồi `cad_sessions` (nếu có từ hai phiên CAD trở lên thì HỎI tôi chọn phiên nào, không tự chọn).
2. Tóm tắt trạng thái trong 2-3 dòng (cầu nối CAD có chạy không, chế độ riêng tư) rồi hỏi tôi muốn làm gì: đọc bản vẽ DXF / tính tải lạnh,
   hay thao tác trên bản vẽ đang mở (chuẩn hoá ống, ống gió nét đơn, phòng - tải - dàn lạnh - tuyến nháp, BOQ, ống đứng).
3. Mọi thay đổi chỉ qua các tool propose_* / export_boq; tôi duyệt trong CAD (Yes/No). Không tự quyết cỡ ống / ống gió.

Yêu cầu của tôi: $ARGUMENTS
