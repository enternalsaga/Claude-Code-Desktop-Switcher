# Spike R4: có cách an toàn để đổi `model_provider` của một thread Codex không?

- Ngày: 2026-12-10. Chỉ đọc mã nguồn, không chạy codex, không đụng dữ liệu thật.
- Nguồn: `openai/codex`, nhánh mặc định, commit `b6ca75f` (2026-12-09), đọc bằng `gh api` (chỉ GET).
  - `codex-rs/app-server-protocol/src/protocol/common.rs` (danh sách RPC),
  - `codex-rs/app-server-protocol/src/protocol/v2/thread.rs` (tham số từng RPC),
  - `codex-rs/app-server/README.md`,
  - `codex-rs/app-server/tests/suite/v2/thread_metadata_update.rs`.
- Chưa kiểm với bản `codex.exe` đang cài trên máy này; câu trả lời là của mã nguồn mới nhất.

## Câu hỏi 1: có RPC nào đổi `threads.model_provider` không?

**Không.**

- Các RPC `thread/*` có trong `common.rs`: `start`, `resume`, `fork`, `archive`, `delete`, `unarchive`, `unsubscribe`, `name/set`, `goal/*`, `queue/*`, `metadata/update`, `attachment/*`, `section/move`, `settings/update`, `memoryMode/set`, `compact/start`, `revert`, `list`, `read`, `search`...
- `thread/metadata/update` (`ThreadMetadataUpdateParams`) chỉ có `threadId`, `projectId`, `gitInfo` (sha, branch, origin) và `daybreakEnabled`. Không có trường provider.
- `thread/start` và `thread/resume` có tham số `modelProvider`, nhưng README nói rõ: "A resume request that explicitly selects a different provider cannot change the thread's saved provider." và "Existing threads retain their provider configuration."

## Câu hỏi 2: đọc lại một rollout mà `session_meta.model_provider` đã đổi thì dòng `threads` có đổi theo không?

**Không có bằng chứng, và dù có cũng không dùng được.** Để thử phải sửa nội dung rollout, mà kế hoạch cấm sửa rollout. README không nói `thread/read` cập nhật provider của một dòng đã tồn tại.

## Phát hiện phụ (dùng được cho Task 3, không bắt buộc)

- Test `thread_metadata_update_repairs_missing_sqlite_row_for_stored_thread` (và bản cho thread đã archive) cho thấy `thread/metadata/update` cũng tạo lại dòng SQLite còn thiếu của một thread đã có rollout. Đây là đường đăng ký thứ hai, bên cạnh `thread/read` mà `Register-CodexThread` đang dùng. **Không đổi gì**: `thread/read` đã được kiểm (S8).

## Kết luận

- Không có đường được hỗ trợ để đổi provider của một thread mà không ghi SQLite.
- `provider-mismatch` **vẫn chỉ báo cáo** (`skipped`, `provider-mismatch`). Task 3 không động vào nó.
