# AI Exam Maker

Web app giúp giáo viên THPT soạn đề thi bằng AI: sinh câu hỏi theo môn, khối, chương, dạng câu và mức độ nhận thức; lưu vào ngân hàng câu hỏi; ghép đề; tổ trưởng chuyên môn duyệt; quản trị viên xuất bản đề để dùng cho thi cử.

Đồ án cuối khóa FCJ/FCAJ, triển khai trên AWS với ngân sách $200.

Ngữ cảnh đầy đủ (nghiệp vụ, phân quyền, kiến trúc, ngân sách, quyết định đã chốt): [`docs/context.md`](docs/context.md). Đọc file này trước khi sửa code.

## Luồng chính

```
Giáo viên sinh câu bằng AI → rà soát, sửa → gửi duyệt câu
 → Tổ trưởng duyệt câu → giáo viên ghép đề từ câu đã duyệt → gửi duyệt đề
 → Tổ trưởng duyệt đề → Quản trị viên xuất bản → in đề học sinh và đáp án (PDF)
```

| Vai trò | Làm được gì |
|---|---|
| Giáo viên (`teacher`) | Sinh câu bằng AI, quản lý câu và đề của mình, gửi duyệt |
| Tổ trưởng (`head`) | Như giáo viên, thêm duyệt câu và đề trong tổ (không duyệt nội dung của chính mình) |
| Quản trị (`admin`) | Quản lý tài khoản, tổ, môn, chương; xuất bản và thu hồi đề; xem thống kê AI. Không tạo câu hỏi hay đề |

Ma trận quyền chi tiết: `docs/context.md` mục 3.2.

## Kiến trúc

```
Trình duyệt ──HTTPS──> Nginx trên EC2 (Let's Encrypt)
                        ├── /*      → frontend tĩnh (Next.js static export)
                        └── /api/*  → .NET API ──> RDS PostgreSQL (private subnet)
                                         │
                                         └──> SQS ──> .NET Worker ──> Amazon Bedrock
Đăng nhập: Amazon Cognito (Managed Login, Authorization Code + PKCE)
Cấu hình và secret: SSM Parameter Store · Log: CloudWatch
```

- Region `ap-southeast-1`. Không dùng CloudFront, Route 53, ALB, NAT Gateway hay Multi-AZ (đánh đổi để giữ ngân sách).
- API và Worker chạy chung một EC2 `t4g.small` (ARM64); RDS `db.t4g.micro` Single-AZ.
- Sinh câu bằng AI chạy bất đồng bộ qua SQS; worker xử lý idempotent theo `jobId`.

## Cấu trúc repo

| Thư mục | Nội dung |
|---|---|
| [`frontend/`](frontend/) | Next.js (App Router, TypeScript, static export), Tailwind CSS, TanStack Query, KaTeX |
| [`backend/`](backend/) | .NET 10: `ExamMaker.Api`, `Application`, `Domain`, `Infrastructure`, `Worker`, test và công cụ bootstrap admin |
| [`infra/`](infra/) | Script và file cấu hình mẫu cho AWS (Nginx, systemd, IAM, Cognito, RDS, SQS, SSM, CloudWatch, deploy) |
| [`docs/`](docs/) | `context.md`, ERD, API contract (`docs/api/openapi.yaml`), runbook |

## Chạy ở máy local

Cần: Node.js 22 (bản CI dùng), .NET SDK 10, PostgreSQL 16, AWS CLI (khi gọi Cognito/SQS/Bedrock thật).

**Backend** (chi tiết cấu hình và migration: [`backend/README.md`](backend/README.md)):

```powershell
cd backend
$env:ASPNETCORE_ENVIRONMENT = "Development"
$env:ConnectionStrings__ExamMaker = Read-Host "Connection string PostgreSQL local"
dotnet ef database update --project src/ExamMaker.Infrastructure
dotnet run --project src/ExamMaker.Api --no-launch-profile --urls http://localhost:5080
```

Ở môi trường Development, nếu chưa cấu hình SQS thì API chỉ ghi log job AI thay vì gửi vào hàng đợi. Cấu hình Cognito cho API: [`docs/a3-auth.md`](docs/a3-auth.md).

**Frontend:**

```powershell
cd frontend
Copy-Item .env.example .env.local   # điền NEXT_PUBLIC_COGNITO_DOMAIN và NEXT_PUBLIC_COGNITO_CLIENT_ID
npm ci
npm run dev                          # http://localhost:3000
```

**Kiểm tra trước khi mở PR** (CI chạy cùng các lệnh này):

```powershell
cd frontend; npm run api:check; npm run lint; npm run typecheck; npm test; npm run build
cd ../backend; dotnet test ExamMaker.slnx
```

Test PostgreSQL thật cần biến `A2_TEST_PG_ADMIN` (xem `backend/README.md`); thiếu biến thì local bỏ qua, CI thì bắt buộc.

## Triển khai

Merge vào `main` sẽ chạy GitHub Actions (xác thực AWS bằng OIDC, không dùng access key):

- **Deploy frontend** khi đổi `frontend/**`: build, đẩy release lên S3, gọi SSM để EC2 đổi symlink Nginx.
- **Deploy backend** khi đổi `backend/**` hoặc script deploy: build `linux-arm64`, chạy EF migration bundle, đổi symlink, restart service; health check lỗi thì tự rollback về bản trước.

Trước khi merge một bản có migration, chụp snapshot RDS bằng tay. Ứng dụng chỉ đọc Parameter Store lúc khởi động, nên đổi tham số xong phải restart `exammaker-api` và `exammaker-worker`.

Runbook: [`docs/aws-runbook.md`](docs/aws-runbook.md) (thứ tự dựng hạ tầng), [`docs/runbooks/cd-backend.md`](docs/runbooks/cd-backend.md), [`docs/aws-o7-frontend-cicd.md`](docs/aws-o7-frontend-cicd.md), [`docs/aws-o6-github-oidc.md`](docs/aws-o6-github-oidc.md).

## Tài khoản người dùng

Không có tự đăng ký. Mọi tài khoản do quản trị viên tạo.

1. **Admin đầu tiên** (một lần, khi DB chưa có admin): chạy công cụ `backend/tools/ExamMaker.Bootstrap`, xem [`docs/a4-user-management.md`](docs/a4-user-management.md) mục "Bootstrap admin đầu tiên".
2. **Giáo viên, tổ trưởng**: admin vào **Quản trị → Người dùng → Tạo tài khoản**, nhập email, họ tên, vai trò và tổ. Cognito gửi thư mời kèm mật khẩu tạm tới email đó.
3. **Người được mời** mở trang web, bấm đăng nhập, nhập email và mật khẩu tạm, rồi đặt mật khẩu mới. Mật khẩu tạm hết hạn sau 7 ngày.

Nếu người được mời báo sai mật khẩu tạm, hoặc thư mời đã hết hạn: admin gửi lại thư mời theo [`docs/runbooks/cognito.md`](docs/runbooks/cognito.md) mục 6.3; đổi mẫu thư mời sang tiếng Việt một lần theo mục 6.4 để tránh lỗi này. "Quên mật khẩu" chỉ dùng được sau khi tài khoản đã đổi mật khẩu lần đầu.

## Đóng góp

Quy trình nhánh và review: [`CONTRIBUTING.md`](CONTRIBUTING.md). Tóm tắt:

- Tạo nhánh `feat/...`, `fix/...`, `infra/...` từ `dev`, mở PR vào `dev` (Squash). `dev` lên `main` bằng PR Merge commit.
- Code, tên biến, commit message, tên nhánh: tiếng Anh. Tài liệu trong `docs/` và giao diện: tiếng Việt.
- Đổi quy tắc nghiệp vụ hoặc kiến trúc thì sửa `docs/context.md` trước rồi mới code.
- Không commit key, connection string, `.env`, `.pem`, account ID/ARN, Elastic IP, domain thật, dữ liệu giáo viên hay đề thi thật, tài liệu có bản quyền. Lộ secret thì thu hồi key ngay, xóa commit là chưa đủ. Xem [`SECURITY.md`](SECURITY.md).
