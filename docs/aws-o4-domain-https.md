# O4 — Domain, DNS, Nginx và HTTPS

Tài liệu này hướng dẫn cấu hình domain `app.<domain>`, chứng chỉ Let's Encrypt và Nginx trên
EC2. Từ 27/11/2026 team **không dùng CloudFront và Route 53**: trình duyệt gọi thẳng Nginx,
Nginx phục vụ frontend tĩnh và proxy `/api/*` tới API (xem `docs/context.md` mục 5.3). Tài
liệu không chứa domain, IP, ARN hoặc secret thật; `<domain>` và `<team-email>` là placeholder.

## 1. Điều kiện trước khi làm

- O2 đã hoàn tất trong Region `ap-southeast-1`; Security Group EC2 mở 80 và 443 cho internet.
- O3 đã tạo EC2, Elastic IP và SSM Session Manager.
- Bootstrap O1 đã chạy qua SSM; Nginx vẫn có thể đang stopped.
- Có domain mà team có quyền tạo DNS record ở nhà cung cấp domain.

Quy ước hostname:

```text
app.<domain> → Elastic IP của EC2 (web + API cùng một hostname)
```

`origin.<domain>` không còn cần. Nếu đã tạo trước đây, có thể xóa bản ghi DNS, server block
Nginx và chứng chỉ của nó sau khi `app.<domain>` chạy ổn.

## 2. DNS

Tại DNS của nhà cung cấp domain:

1. Tạo bản ghi `A` cho `app.<domain>` trỏ tới Elastic IP của EC2.
2. Kiểm tra DNS đã phân giải đúng trước khi xin Let's Encrypt:

   ```text
   nslookup app.<domain>
   ```

Không commit địa chỉ IP vào repository.

## 3. Cài cấu hình HTTP-only cho ACME

Mở **Systems Manager → Session Manager → Start session** vào EC2, chép các file O1 lên máy
theo quy trình deploy của team. Trong shell SSM:

1. Xóa hoặc đổi tên `/etc/nginx/conf.d/default.conf` nếu nó tạo server block port 80 trùng.
2. Chép `infra/nginx/acme-http.conf.example` thành file trong `/etc/nginx/conf.d/`.
3. Thay `app.example.invalid` bằng `app.<domain>`.
4. Kiểm tra và bật Nginx:

   ```bash
   sudo nginx -t
   sudo systemctl enable --now nginx
   ```

5. URL challenge phải đọc từ `/var/www/letsencrypt`; request HTTP khác trả `404`. Không bật
   cấu hình HTTPS trước khi có chứng chỉ.

## 4. Xin Let's Encrypt

Chỉ chạy sau khi `app.<domain>` đã trỏ đúng Elastic IP và port 80 phục vụ challenge:

```bash
sudo certbot certonly --webroot -w /var/www/letsencrypt \
  -d app.<domain> --email <team-email> --agree-tos --no-eff-email
```

Kiểm tra hai file sau tồn tại:

```text
/etc/letsencrypt/live/app.<domain>/fullchain.pem
/etc/letsencrypt/live/app.<domain>/privkey.pem
```

## 5. Cấu hình Nginx HTTPS

1. Chép `infra/nginx/exammaker.conf.example` vào `/etc/nginx/conf.d/exammaker.conf`.
2. Thay `app.example.invalid` bằng `app.<domain>` ở `server_name` và đường dẫn chứng chỉ.
3. Tạo thư mục frontend nếu chưa có (O7 sẽ tạo symlink `current`):

   ```bash
   sudo install -d -o nginx -g nginx -m 0755 /var/www/exammaker-frontend
   ```

4. Gỡ hoặc đổi tên config HTTP-only (server block port 80 đã nằm trong file mới), rồi kiểm tra:

   ```bash
   sudo nginx -t
   sudo systemctl reload nginx
   ```

Cấu hình này:

- port 80: phục vụ ACME, mọi request khác redirect 301 sang HTTPS;
- `/api/*`: proxy tới `127.0.0.1:5000`, giữ nguyên tiền tố `/api`, `Cache-Control: no-store`;
- `/_next/static/*`: cache 1 năm (`immutable`); HTML và file khác cache 60 giây;
- deep link: `try_files $uri $uri/index.html $uri/ =404` (thay CloudFront Function);
- thêm `Strict-Transport-Security`, `X-Content-Type-Options`, `Referrer-Policy` và
  `Content-Security-Policy: frame-ancestors 'none'`.

## 6. Timer gia hạn chứng chỉ

1. Cài deploy hook:

   ```bash
   sudo install -o root -g root -m 0750 \
     infra/certbot/renewal-hooks/deploy/10-reload-nginx.sh.example \
     /etc/letsencrypt/renewal-hooks/deploy/10-reload-nginx.sh
   ```

2. Cài hai unit:

   ```bash
   sudo install -o root -g root -m 0644 infra/systemd/certbot-renew.service.example \
     /etc/systemd/system/certbot-renew.service
   sudo install -o root -g root -m 0644 infra/systemd/certbot-renew.timer.example \
     /etc/systemd/system/certbot-renew.timer
   sudo systemctl daemon-reload
   sudo systemctl enable --now certbot-renew.timer
   ```

3. Kiểm tra timer:

   ```bash
   systemctl list-timers certbot-renew.timer
   systemctl status certbot-renew.timer --no-pager
   ```

Certbot chỉ chạy deploy hook sau khi gia hạn thành công; hook kiểm tra `nginx -t` rồi reload.
Không dùng `certbot renew --force-renewal` trong demo vì có thể chạm giới hạn Let's Encrypt.

## 7. Forwarded headers

API bật `ForwardedHeaders`, chỉ tin proxy loopback `127.0.0.1`, `ForwardLimit = 1`. Nginx
**ghi đè** `X-Forwarded-For` bằng `$remote_addr` (không dùng `$proxy_add_x_forwarded_for`),
nên client không chèn được IP giả qua header. Nginx cũng đặt `X-Forwarded-Proto`.

Không dùng lại map `CloudFront-Viewer-Address` của cấu hình cũ: không còn CloudFront đứng
trước, client có thể tự gửi header đó để giả IP.

## 8. Kiểm tra sau khi cấu hình

Từ máy bất kỳ:

```bash
curl -sI http://app.<domain>/exams/        # 301 → https://app.<domain>/exams/
curl -sI https://app.<domain>/             # 200, có Strict-Transport-Security
curl -sI "https://app.<domain>/exams/view/?id=x"   # 200 (deep link)
curl -s -o /dev/null -w '%{http_code}\n' https://app.<domain>/api/v1/me   # 401 khi chưa đăng nhập
```

Trên EC2 (health không mở qua Nginx):

```bash
curl -fsS http://127.0.0.1:5000/health
```

## 9. Checklist O4

- [ ] `app.<domain>` phân giải tới Elastic IP của EC2.
- [ ] Nginx HTTP-only đã phục vụ ACME trước khi xin chứng chỉ.
- [ ] Chứng chỉ Let's Encrypt cho `app.<domain>` tồn tại trên EC2.
- [ ] Nginx HTTPS dùng đúng domain; port 80 chỉ ACME + redirect.
- [ ] Response HTML có đủ 4 security header; `/_next/static/*` có `immutable`.
- [ ] `/api/*` trả `Cache-Control: no-store`; `/api/v1/me` không token trả 401.
- [ ] `certbot-renew.timer` enabled và active; deploy hook chạy `nginx -t` rồi reload.
- [ ] API chạy `UseForwardedHeaders` trước request logging/authentication.
- [ ] Không có domain, IP, ARN, private key hoặc secret thật trong Git.
