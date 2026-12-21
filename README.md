# WWKeyMouse

Điều khiển chuột bằng bàn phím trên Windows - cho máy không dùng được chuột, kể cả khi điều khiển từ xa qua Parsec.

- `WWKeyMouse/` - lõi chạy nền, Native AOT + Win32 thuần (hook bàn phím, SendInput, icon khay, máy chủ MCP `--mcp`).
- `WWKeyMouse.Settings/` - cửa sổ cài đặt WPF, chỉ chạy khi mở.
- `WWKeyMouse.Shared/` - cấu hình, engine, logic thuần dùng chung.
- `WWKeyMouse.Tests/` - unit test (`dotnet test WWKeyMouse.Tests`) và e2e (`WWKeyMouse.Tests/e2e/Run-E2E.ps1`).

## Tải về

Trang [Releases](https://github.com/MVB-Ilah/WWKeyMouse/releases): `WWKeyMouse-x.y.z-setup.exe` (bộ cài, không cần quyền admin)
hoặc `WWKeyMouse-x.y.z-win-x64-portable.zip`. Máy dùng không cần cài .NET.

Bản cài bằng bộ cài tự cập nhật được: cửa sổ cài đặt → tab **Thông tin** → **Kiểm tra cập nhật** → **Cập nhật ngay**.
Bộ cài được kiểm SHA-256 với mã băm GitHub công bố trước khi chạy.

## Build

Cần .NET 10 SDK và Visual Studio có "Desktop development with C++" (cho Native AOT).

```powershell
.\WWKeyMouse\publish.ps1            # artifacts\: thư mục chạy, zip portable, bộ cài Inno
```

## Phát hành

1. Tăng `<Version>` trong `WWKeyMouse/WWKeyMouse.csproj` và `WWKeyMouse.Settings/WWKeyMouse.Settings.csproj`.
2. Commit, rồi đẩy tag có chú thích (nội dung chú thích thành ghi chú phát hành, hiện trong app):

```powershell
git tag -a v1.2.0 -m "Có gì mới..."
git push origin v1.2.0
```

GitHub Actions (`.github/workflows/release.yml`) test, đóng gói và đăng release kèm bộ cài + zip.
