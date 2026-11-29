# Khung hạ tầng AWS

Thư mục này chứa các file mẫu triển khai theo AWS Console cho demo AI Exam Maker. Đây là
khung cấu hình, chưa phải IaC hoàn chỉnh. Xem [`../docs/aws-runbook.md`](../docs/aws-runbook.md)
để biết thứ tự triển khai.

## Phạm vi

- `bootstrap/`: mẫu user-data cho EC2 ARM64.
- `nginx/`: mẫu Nginx cho `app.<domain>`: HTTP-01, TLS, phục vụ frontend tĩnh và proxy `/api/*` tới API.
- `systemd/`: mẫu service cho API, Worker và timer gia hạn Certbot.
- `certbot/`: deploy hook kiểm tra và reload Nginx sau khi chứng chỉ gia hạn thành công.
- `cloudfront-function/`: **không còn dùng** (đã bỏ CloudFront từ 27/11/2026; Nginx tự ghép `index.html`). Giữ lại vì CI vẫn chạy test của nó; có thể xóa ở PR sau cùng với bước test trong `ci.yml`.
- `iam/`: policy mẫu cho instance profile EC2 và GitHub Actions OIDC frontend/backend; thay
  placeholder trong AWS, không commit ARN thật. Xem thêm
  [`../docs/aws-o6-github-oidc.md`](../docs/aws-o6-github-oidc.md),
  [`iam/github-actions-oidc-trust-policy.example.json`](iam/github-actions-oidc-trust-policy.example.json),
  [`iam/github-actions-frontend-deploy-policy.example.json`](iam/github-actions-frontend-deploy-policy.example.json),
  [`iam/github-actions-backend-oidc-trust-policy.example.json`](iam/github-actions-backend-oidc-trust-policy.example.json)
  và [`iam/github-actions-backend-deploy-policy.example.json`](iam/github-actions-backend-deploy-policy.example.json).
- `cognito/`: script dựng và xác minh Cognito User Pool, nhóm người dùng và App Client (Task O9 — xem [`../docs/runbooks/cognito.md`](../docs/runbooks/cognito.md)).
- `rds/`: script dựng, xác minh 15 tiêu chí và kịch bản Restore Drill cho Amazon RDS PostgreSQL 16 (Task O10 — xem [`../docs/runbooks/rds.md`](../docs/runbooks/rds.md)).
- `sqs/`: script dựng và xác minh Amazon SQS + DLQ cho pipeline AI (Task O11 — xem [`../docs/runbooks/sqs.md`](../docs/runbooks/sqs.md)).
- `ssm/`: script chuẩn hóa và xác minh cây tham số AWS Systems Manager Parameter Store (Task O12 — xem [`../docs/runbooks/parameter-store.md`](../docs/runbooks/parameter-store.md)).
- `cloudwatch/`: script dựng và xác minh CloudWatch Log Group (retention 7 ngày), 4 Metric Filters, SNS Topic và 10 CloudWatch Alarms trong ngưỡng Free Tier (Task O13 — xem [`../docs/runbooks/cloudwatch.md`](../docs/runbooks/cloudwatch.md)).
- `budgets/`: script thiết lập và kiểm tra cảnh báo ngân sách AWS Budgets $200 (Task O14 — xem [`../docs/runbooks/budgets.md`](../docs/runbooks/budgets.md)).
- `deploy/`: script thiết lập hạ tầng OIDC/S3, triển khai trên EC2 (kèm EF migration bundle & auto-rollback), rollback thủ công và xác minh CI/CD backend (Task O15 — xem [`../docs/runbooks/cd-backend.md`](../docs/runbooks/cd-backend.md)).

## Quy tắc placeholder

Các file có đuôi `.example` chỉ chứa placeholder. Thay thế trong lúc triển khai hoặc lấy giá
trị từ AWS Systems Manager Parameter Store. Không commit secret, account ID, resource ID,
ARN, private key hoặc domain production thật vào thư mục này.

VPC, subnet, Security Group, EC2, S3 và DNS thật được tạo theo hướng dẫn ở O2–O4 (O5 CloudFront không còn dùng).
Cognito (O9) và RDS PostgreSQL (O10) được triển khai và kiểm tra tự động thông qua các script
trong `infra/cognito/` và `infra/rds/` kết hợp lưu trữ tham số an toàn trong SSM Parameter Store.
O1 không tự provision tài nguyên AWS.
