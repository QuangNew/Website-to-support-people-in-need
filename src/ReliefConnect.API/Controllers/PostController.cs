using System.Security.Claims;
using System.Security.Cryptography;
using Ganss.Xss;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using ReliefConnect.Core.DTOs;
using ReliefConnect.Core.Entities;
using ReliefConnect.Core.Enums;
using ReliefConnect.API.Extensions;
using ReliefConnect.Core.Interfaces;
using ReliefConnect.Infrastructure.Data;

namespace ReliefConnect.API.Controllers;

[ApiController]
[Route("api/social")]
public class PostController : ControllerBase
{
    private const long MaxImageUploadBytes = 5 * 1024 * 1024;
    private static readonly Dictionary<string, string[]> AllowedImageExtensionsByContentType = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/jpeg"] = [".jpg", ".jpeg"],
        ["image/png"] = [".png"],
        ["image/webp"] = [".webp"]
    };

    private readonly IPostRepository _postRepo;
    private readonly AppDbContext _db;
    private readonly HtmlSanitizer _sanitizer;
    private readonly ILogger<PostController> _logger;
    private readonly IContentModerationService _moderation;
    private readonly INotificationService _notifications;
    private readonly ISpamGuardService _spamGuard;

    public PostController(IPostRepository postRepo, AppDbContext db, HtmlSanitizer sanitizer, ILogger<PostController> logger, IContentModerationService moderation, INotificationService notifications, ISpamGuardService spamGuard)
    {
        _postRepo = postRepo;
        _db = db;
        _sanitizer = sanitizer;
        _logger = logger;
        _moderation = moderation;
        _notifications = notifications;
        _spamGuard = spamGuard;
    }

    private string? GetUserId() => User.FindFirstValue(ClaimTypes.NameIdentifier);

    // GET /api/social/posts?cursor=&limit=10&category=&role=&sort=
    [HttpGet("posts")]
    public async Task<IActionResult> GetPosts(
        [FromQuery] string? cursor,
        [FromQuery] int limit = 10,
        [FromQuery] string? category = null,
        [FromQuery] string? role = null,
        [FromQuery] string? sort = null)
    {
        if (limit < 1) limit = 1;
        if (limit > 50) limit = 50;

        PostCategory? cat = !string.IsNullOrEmpty(category) && Enum.TryParse<PostCategory>(category, true, out var parsed)
            ? parsed
            : null;

        RoleEnum? roleFilter = !string.IsNullOrEmpty(role) && Enum.TryParse<RoleEnum>(role, true, out var parsedRole)
            ? parsedRole
            : null;

        var userId = GetUserId();
        var (posts, nextCursor) = await _postRepo.GetPostsWithCountsAsync(cursor, limit, category: cat, roleFilter: roleFilter, sort: sort);
        var items = posts.Select(p => MapWithCountsToDto(p, userId));

        return Ok(new PaginatedResponse<PostResponseDto>
        {
            Items = items,
            NextCursor = nextCursor
        });
    }

    // GET /api/social/posts/{id}
    [HttpGet("posts/{id}")]
    public async Task<IActionResult> GetPost(int id)
    {
        var post = await _postRepo.GetPostWithDetailsAsync(id);
        if (post == null) return NotFound();

        var userId = GetUserId();
        return Ok(MapToDto(post, userId));
    }

    // POST /api/social/upload-image
    [Authorize]
    [HttpPost("upload-image")]
    public async Task<IActionResult> UploadImage(IFormFile file)
    {
        if (file == null || file.Length == 0)
            return BadRequest(new { message = "No file uploaded" });

        if (!AllowedImageExtensionsByContentType.TryGetValue(file.ContentType, out var allowedExtensions))
            return BadRequest(new { message = "Only JPG, PNG, WEBP allowed" });

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!allowedExtensions.Contains(extension))
            return BadRequest(new { message = "Invalid file extension" });

        if (file.Length > MaxImageUploadBytes)
            return BadRequest(new { message = "File too large (max 5MB)" });

        if (!await HasValidImageSignatureAsync(file, file.ContentType))
            return BadRequest(new { message = "Invalid image file" });

        if (Environment.GetEnvironmentVariable("RENDER") == "true")
            return StatusCode(503, new { message = "Không thể lưu ảnh lên Supabase. Vui lòng thử lại." });

        _logger.LogWarning("Local file upload used — files stored in wwwroot/uploads are ephemeral on Azure. Configure Supabase Storage for production.");

        var uploadsDir = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads");
        var now = DateTime.UtcNow;
        var datePath = Path.Combine(now.ToString("yyyy"), now.ToString("MM"), now.ToString("dd"));
        var targetDir = Path.Combine(uploadsDir, datePath);
        Directory.CreateDirectory(targetDir);

        var fileName = $"{CreateUnpredictableFileStem()}{NormalizeImageExtension(extension)}";
        var filePath = Path.Combine(targetDir, fileName);

        await using (var stream = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await file.CopyToAsync(stream);
        }

        var imageUrl = $"/uploads/{now:yyyy}/{now:MM}/{now:dd}/{fileName}";
        return Ok(new { imageUrl });
    }

    private static string NormalizeImageExtension(string extension)
    {
        return extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ? ".jpg" : extension;
    }

    private static string CreateUnpredictableFileStem()
    {
        return Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
    }

    private static async Task<bool> HasValidImageSignatureAsync(IFormFile file, string contentType)
    {
        var buffer = new byte[12];
        await using var stream = file.OpenReadStream();
        var read = await stream.ReadAsync(buffer);

        return contentType.ToLowerInvariant() switch
        {
            "image/jpeg" => read >= 3 && buffer[0] == 0xFF && buffer[1] == 0xD8 && buffer[2] == 0xFF,
            "image/png" => read >= 8
                && buffer[0] == 0x89
                && buffer[1] == 0x50
                && buffer[2] == 0x4E
                && buffer[3] == 0x47
                && buffer[4] == 0x0D
                && buffer[5] == 0x0A
                && buffer[6] == 0x1A
                && buffer[7] == 0x0A,
            "image/webp" => read >= 12
                && buffer[0] == 0x52
                && buffer[1] == 0x49
                && buffer[2] == 0x46
                && buffer[3] == 0x46
                && buffer[8] == 0x57
                && buffer[9] == 0x45
                && buffer[10] == 0x42
                && buffer[11] == 0x50,
            _ => false
        };
    }

    // POST /api/social/posts
    [Authorize]
    [HttpPost("posts")]
    public async Task<IActionResult> CreatePost([FromBody] CreatePostDto dto)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized();

        // ── Spam Guard ──
        var spamCheck = await _spamGuard.CheckPostAsync(userId);
        if (spamCheck.Verdict == SpamVerdict.Suspend)
        {
            await _spamGuard.SuspendForSpamAsync(userId, "Đăng bài quá nhiều (>4 bài/giờ)");
            return StatusCode(429, new { message = "Tài khoản của bạn đã bị tạm khóa do đăng bài quá nhiều.", suspended = true });
        }

        if (!Enum.TryParse<PostCategory>(dto.Category, true, out var category))
            return BadRequest(new { message = "Danh mục không hợp lệ. Chọn: Livelihood, Medical, Education, Volunteer, Appeal" });

        int? tagId = category switch
        {
            PostCategory.Livelihood => 1,
            PostCategory.Medical => 2,
            PostCategory.Education => 3,
            _ => null
        };

        var author = await _db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.FullName, u.UserName, u.AvatarUrl, u.Role })
            .FirstOrDefaultAsync();

        var post = new Post
        {
            Content = _sanitizer.Sanitize(dto.Content),
            Category = category,
            CategoryId = tagId,
            ImageUrl = dto.ImageUrl,
            AuthorId = userId,
            CreatedAt = DateTime.UtcNow,
            IsApproved = false
        };

        var created = await _postRepo.AddAsync(post);
        await this.LogUserActivity(_db, "PostCreated", $"Created pending post #{created.Id}; category={created.Category}; post={created.Id}", userId, author?.FullName ?? author?.UserName);

        var response = new PostResponseDto
        {
            Id = created.Id,
            Content = created.Content,
            ImageUrl = created.ImageUrl,
            Category = created.Category.ToString(),
            CreatedAt = created.CreatedAt,
            AuthorId = userId,
            AuthorName = author?.FullName ?? author?.UserName ?? "Ẩn danh",
            AuthorAvatar = author?.AvatarUrl,
            AuthorRole = author?.Role.ToString() ?? "Guest",
            LikeCount = 0,
            LoveCount = 0,
            PrayCount = 0,
            CommentCount = 0,
            IsApproved = false,
            ApprovalStatus = "Pending"
        };

        var payload = new
        {
            post = response,
            pendingApproval = true,
            message = "Bài viết đã được gửi và đang chờ quản trị viên duyệt."
        };

        // Attach spam warning if approaching limit
        if (spamCheck.Verdict == SpamVerdict.Warning)
            return Ok(new { payload.post, payload.pendingApproval, payload.message, spamWarning = spamCheck.WarningMessage });

        return Ok(payload);
    }

    [Authorize]
    [HttpPost("posts/{postId}/reports")]
    public async Task<IActionResult> ReportPost(int postId, [FromBody] ReportPostDto dto)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized();

        var reason = dto.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
            return BadRequest(new { message = "Vui lòng nhập lý do báo cáo." });

        var post = await _db.Posts
            .AsNoTracking()
            .Where(p => p.Id == postId && !p.IsDeleted)
            .Select(p => new { p.AuthorId })
            .FirstOrDefaultAsync();

        if (post == null)
            return NotFound(new { message = "Bài viết không tồn tại." });

        if (post.AuthorId == userId)
            return BadRequest(new { message = "Bạn không thể báo cáo bài viết của chính mình." });

        var hasPendingReport = await _db.Reports
            .AsNoTracking()
            .AnyAsync(r => r.PostId == postId && r.ReporterId == userId && r.Status == ReportStatus.Pending);

        if (hasPendingReport)
            return Conflict(new { message = "Bạn đã báo cáo bài viết này và đang chờ xử lý." });

        _db.Reports.Add(new Report
        {
            PostId = postId,
            ReporterId = userId,
            Reason = reason,
            Status = ReportStatus.Pending,
            CreatedAt = DateTime.UtcNow,
        });

        await _db.SaveChangesAsync();

        try
        {
            await _notifications.SendToRoleAsync((int)RoleEnum.Admin, $"Có báo cáo mới cho bài viết #{postId}.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send admin report notification for post {PostId}", postId);
        }

        return Ok(new { message = "Đã gửi báo cáo để quản trị viên xem xét." });
    }

    // POST /api/social/posts/{postId}/reactions
    [Authorize]
    [HttpPost("posts/{postId}/reactions")]
    public async Task<IActionResult> AddReaction(int postId, [FromBody] AddReactionDto dto)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized();

        // Lightweight existence check — no full entity load
        var postExists = await _db.Posts.AnyAsync(p => p.Id == postId && !p.IsDeleted && p.IsApproved);
        if (!postExists) return NotFound();

        if (!Enum.TryParse<ReactionType>(dto.Type, true, out var reactionType))
            return BadRequest(new { message = "Loại reaction không hợp lệ. Chọn: Like, Love, Pray" });

        bool wasToggledOff = false;
        bool wasChanged = false;

        // Retry once on duplicate-key race condition (double-click)
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var existing = await _db.Reactions
                .AsTracking()
                .FirstOrDefaultAsync(r => r.PostId == postId && r.UserId == userId);

            if (existing != null)
            {
                if (existing.Type == reactionType)
                {
                    _db.Reactions.Remove(existing);
                    wasToggledOff = true;
                }
                else
                {
                    existing.Type = reactionType;
                    wasChanged = true;
                }
            }
            else
            {
                _db.Reactions.Add(new Reaction
                {
                    PostId = postId,
                    UserId = userId,
                    Type = reactionType,
                    CreatedAt = DateTime.UtcNow
                });
            }

            try
            {
                await _db.SaveChangesAsync();
                break; // success
            }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException pg && pg.SqlState == "23505")
            {
                if (attempt == 1) throw; // second attempt failed, give up
                // Detach tracked entries so the retry starts clean
                foreach (var entry in _db.ChangeTracker.Entries().ToList())
                    entry.State = Microsoft.EntityFrameworkCore.EntityState.Detached;
            }
        }

        // Single aggregation query for all counts
        var reactionData = await _db.Reactions
            .AsNoTracking()
            .Where(r => r.PostId == postId)
            .GroupBy(r => r.Type)
            .Select(g => new { Type = g.Key, Count = g.Count() })
            .ToListAsync();

        var userReaction = wasToggledOff ? (ReactionType?)null : reactionType;
        var reactionAction = wasToggledOff
            ? "PostReactionRemoved"
            : wasChanged
                ? "PostReactionChanged"
                : "PostReactionAdded";
        await this.LogUserActivity(_db, reactionAction, $"{reactionAction} on post #{postId}; post={postId}; reaction={reactionType}");

        return Ok(new
        {
            likeCount = reactionData.FirstOrDefault(c => c.Type == ReactionType.Like)?.Count ?? 0,
            loveCount = reactionData.FirstOrDefault(c => c.Type == ReactionType.Love)?.Count ?? 0,
            prayCount = reactionData.FirstOrDefault(c => c.Type == ReactionType.Pray)?.Count ?? 0,
            userReaction = userReaction?.ToString()
        });
    }

    // GET /api/social/posts/{postId}/comments?cursor=&limit=10
    [HttpGet("posts/{postId}/comments")]
    public async Task<IActionResult> GetComments(int postId, [FromQuery] string? cursor, [FromQuery] int limit = 20)
    {
        if (limit < 1) limit = 1;
        if (limit > 50) limit = 50;

        var postExists = await _db.Posts.AnyAsync(p => p.Id == postId && !p.IsDeleted && p.IsApproved);
        if (!postExists) return NotFound();

        var query = _db.Comments
            .AsNoTracking()
            .Include(c => c.User)
            .Include(c => c.ParentComment).ThenInclude(parent => parent!.User)
            .Where(c => c.PostId == postId && !c.IsHidden)
            .OrderByDescending(c => c.CreatedAt)
            .AsQueryable();

        if (!string.IsNullOrEmpty(cursor) && int.TryParse(cursor, out var cursorId))
        {
            query = query.Where(c => c.Id < cursorId);
        }

        var comments = await query.Take(limit + 1).ToListAsync();
        string? nextCursor = null;
        if (comments.Count > limit)
        {
            nextCursor = comments[limit].Id.ToString();
            comments = comments.Take(limit).ToList();
        }

        var items = comments.Select(c => new CommentResponseDto
        {
            Id = c.Id,
            Content = c.Content,
            CreatedAt = c.CreatedAt,
            UserId = c.UserId,
            UserName = c.User?.FullName ?? c.User?.UserName ?? "Ẩn danh",
            UserAvatar = c.User?.AvatarUrl,
            ParentCommentId = c.ParentCommentId,
            ParentUserId = c.ParentComment?.UserId,
            ParentUserName = c.ParentComment?.User?.FullName ?? c.ParentComment?.User?.UserName
        });

        return Ok(new PaginatedResponse<CommentResponseDto>
        {
            Items = items,
            NextCursor = nextCursor
        });
    }

    // POST /api/social/posts/{postId}/comments
    [Authorize]
    [HttpPost("posts/{postId}/comments")]
    public async Task<IActionResult> AddComment(int postId, [FromBody] CreateCommentDto dto)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized();

        // Check if user is banned
        var user = await _db.Users.FindAsync(userId);
        if (user == null) return Unauthorized();
        if (user.IsSuspended)
            return StatusCode(403, new { message = "Tài khoản của bạn đã bị khóa do vi phạm tiêu chuẩn cộng đồng." });

        // ── Spam Guard ──
        var spamCheck = await _spamGuard.CheckCommentAsync(userId);
        if (spamCheck.Verdict == SpamVerdict.Suspend)
        {
            await _spamGuard.SuspendForSpamAsync(userId, "Bình luận quá nhiều (>10 comment/phút)");
            return StatusCode(429, new { message = "Tài khoản của bạn đã bị tạm khóa do bình luận quá nhiều.", suspended = true });
        }

        var postExists = await _db.Posts.AnyAsync(p => p.Id == postId && !p.IsDeleted && p.IsApproved);
        if (!postExists) return NotFound();

        var parentComment = dto.ParentCommentId.HasValue
            ? await _db.Comments
                .AsNoTracking()
                .Where(c => c.Id == dto.ParentCommentId.Value && c.PostId == postId && !c.IsHidden)
                .Select(c => new
                {
                    c.Id,
                    c.UserId,
                    UserName = c.User != null ? (c.User.FullName ?? c.User.UserName ?? "Ẩn danh") : "Ẩn danh"
                })
                .FirstOrDefaultAsync()
            : null;

        if (dto.ParentCommentId.HasValue && parentComment == null)
            return BadRequest(new { message = "Bình luận cha không tồn tại hoặc đã bị ẩn." });

        var sanitizedContent = _sanitizer.Sanitize(dto.Content).Trim();

        // ── Content Moderation Check ──
        var violationReason = _moderation.CheckContent(dto.Content);
        if (violationReason != null)
        {
            // Record violation
            user.ViolationCount++;
            var violation = new ContentViolation
            {
                UserId = userId,
                Content = dto.Content,
                Reason = violationReason,
                StrikeNumber = user.ViolationCount,
                IsAutoDetected = true,
                CreatedAt = DateTime.UtcNow
            };

            // Create warning notification
            string warningMessage;
            if (user.ViolationCount >= 3)
            {
                // 3rd strike → permanent ban
                user.IsSuspended = true;
                user.SuspendedUntil = null; // permanent
                user.BanReason = $"Vi phạm tiêu chuẩn cộng đồng lần thứ 3 (tự động). Lý do: {violationReason}";
                warningMessage = $"⛔ Tài khoản của bạn đã bị KHÓA VĨNH VIỄN do vi phạm tiêu chuẩn cộng đồng lần thứ 3. Lý do: {violationReason}";
                _logger.LogWarning("User {UserId} permanently banned: 3rd content violation ({Reason})", userId, violationReason);
            }
            else
            {
                warningMessage = $"⚠️ Cảnh cáo lần {user.ViolationCount}/3: Bình luận của bạn vi phạm tiêu chuẩn cộng đồng ({violationReason}). Vi phạm thêm {3 - user.ViolationCount} lần nữa sẽ bị khóa tài khoản.";
                _logger.LogInformation("Content violation #{Count} for user {UserId}: {Reason}", user.ViolationCount, userId, violationReason);
            }

            // Persist state changes in smaller steps to avoid Supabase pooler issues
            // with batched INSERT ... RETURNING commands.
            await _db.SaveChangesAsync();

            _db.ContentViolations.Add(violation);
            await _db.SaveChangesAsync();

            await _notifications.SendAsync(userId, warningMessage);

            return StatusCode(422, new
            {
                message = warningMessage,
                violationCount = user.ViolationCount,
                isBanned = user.IsSuspended
            });
        }

        if (string.IsNullOrWhiteSpace(sanitizedContent))
            return BadRequest(new { message = "Nội dung bình luận không hợp lệ." });

        var finalContent = sanitizedContent;
        if (parentComment != null)
        {
            var replyTag = $"@{parentComment.UserName}";
            if (!finalContent.StartsWith(replyTag, StringComparison.OrdinalIgnoreCase))
                finalContent = $"{replyTag} {finalContent}";
        }

        var comment = new Comment
        {
            Content = finalContent,
            PostId = postId,
            UserId = userId,
            ParentCommentId = parentComment?.Id,
            CreatedAt = DateTime.UtcNow
        };

        _db.Comments.Add(comment);
        await _db.SaveChangesAsync();
        var commentDetails = parentComment != null
            ? $"Replied to comment #{parentComment.Id} on post #{postId}; post={postId}; comment={comment.Id}; target={parentComment.UserId}"
            : $"Commented on post #{postId}; post={postId}; comment={comment.Id}";
        await this.LogUserActivity(_db, "CommentCreated", commentDetails, userId, user.FullName ?? user.UserName);

        var commentDto = new CommentResponseDto
        {
            Id = comment.Id,
            Content = comment.Content,
            CreatedAt = comment.CreatedAt,
            UserId = userId,
            UserName = user.FullName ?? user.UserName ?? "Ẩn danh",
            UserAvatar = user.AvatarUrl,
            ParentCommentId = comment.ParentCommentId,
            ParentUserId = parentComment?.UserId,
            ParentUserName = parentComment?.UserName
        };

        // Attach spam warning if approaching limit
        if (spamCheck.Verdict == SpamVerdict.Warning)
            return CreatedAtAction(nameof(GetComments), new { postId }, new { comment = commentDto, spamWarning = spamCheck.WarningMessage });

        return CreatedAtAction(nameof(GetComments), new { postId }, commentDto);
    }

    // GET /api/social/users/{userId}/wall?cursor=&limit=10
    [HttpGet("users/{userId}/wall")]
    public async Task<IActionResult> GetUserWall(string userId, [FromQuery] string? cursor, [FromQuery] int limit = 10)
    {
        if (limit < 1) limit = 1;
        if (limit > 50) limit = 50;

        var currentUserId = GetUserId();
        var (posts, nextCursor) = await _postRepo.GetPostsWithCountsAsync(cursor, limit, userId: userId);
        var items = posts.Select(p => MapWithCountsToDto(p, currentUserId));

        return Ok(new PaginatedResponse<PostResponseDto>
        {
            Items = items,
            NextCursor = nextCursor
        });
    }

    // DELETE /api/social/posts/{id}
    [Authorize]
    [HttpDelete("posts/{id}")]
    public async Task<IActionResult> DeletePost(int id, [FromBody] DeletePostRequestDto dto)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized();

        var post = await _db.Posts
            .AsTracking()
            .Where(p => p.Id == id && !p.IsDeleted)
            .FirstOrDefaultAsync();

        if (post == null) return NotFound();

        var reason = dto.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
            return BadRequest(new { message = "Vui lòng nhập lý do xóa bài viết." });

        if (reason.Length > 500)
            return BadRequest(new { message = "Lý do xóa bài viết không được vượt quá 500 ký tự." });

        if (post.AuthorId != userId)
        {
            var userRole = await _db.Users
                .AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => u.Role)
                .FirstOrDefaultAsync();
            if (userRole != RoleEnum.Admin)
                return Forbid();
        }

        // Soft-delete: mark as deleted instead of removing
        post.IsDeleted = true;
        post.DeletedAt = DateTime.UtcNow;
        post.DeletedByAdminId = post.AuthorId != userId ? userId : null;
        post.DeletedReason = reason;
        await _db.SaveChangesAsync();
        var deleteAction = post.AuthorId == userId ? "UserPostDeleted" : "PostDeleted";
        await this.LogUserActivity(_db, deleteAction, $"Soft-deleted post #{id}; post={id}; reason={reason}");

        return Ok(new { message = "Đã xóa bài viết.", reason });
    }

    private static string GetApprovalStatus(Post post)
    {
        if (post.IsApproved) return "Approved";
        return post.RejectedAt.HasValue ? "Rejected" : "Pending";
    }

    /// <summary>
    /// Maps a <see cref="PostWithCounts"/> (from <see cref="IPostRepository.GetPostsWithCountsAsync"/>) to the
    /// response DTO using pre-computed counts — no in-memory collection iteration required.
    /// Used by list endpoints (GetPosts, GetUserWall).
    /// </summary>
    private static PostResponseDto MapWithCountsToDto(PostWithCounts pwc, string? currentUserId = null) => new()
    {
        Id           = pwc.Post.Id,
        Content      = pwc.Post.Content,
        ImageUrl     = pwc.Post.ImageUrl,
        Category     = pwc.Post.Category.ToString(),
        CreatedAt    = pwc.Post.CreatedAt,
        AuthorId     = pwc.Post.AuthorId,
        AuthorName   = pwc.Post.Author?.FullName ?? pwc.Post.Author?.UserName ?? "Ẩn danh",
        AuthorAvatar = pwc.Post.Author?.AvatarUrl,
        AuthorRole   = pwc.Post.Author?.Role.ToString() ?? "Guest",
        LikeCount    = pwc.LikeCount,
        LoveCount    = pwc.LoveCount,
        PrayCount    = pwc.PrayCount,
        CommentCount = pwc.CommentCount,
        UserReaction = pwc.UserReaction?.ToString(),
        IsApproved = pwc.Post.IsApproved,
        ApprovalStatus = GetApprovalStatus(pwc.Post)
    };

    /// <summary>
    /// Maps a fully-loaded <see cref="Post"/> entity (with Reactions/Comments Included) to the response DTO.
    /// Used by single-post operations: GetPost, CreatePost.
    /// </summary>
    private static PostResponseDto MapToDto(Post p, string? currentUserId)
    {
        return new PostResponseDto
        {
            Id = p.Id,
            Content = p.Content,
            ImageUrl = p.ImageUrl,
            Category = p.Category.ToString(),
            CreatedAt = p.CreatedAt,
            AuthorId = p.AuthorId,
            AuthorName = p.Author?.FullName ?? p.Author?.UserName ?? "Ẩn danh",
            AuthorAvatar = p.Author?.AvatarUrl,
            AuthorRole = p.Author?.Role.ToString() ?? "Guest",
            LikeCount = p.Reactions?.Count(r => r.Type == ReactionType.Like) ?? 0,
            LoveCount = p.Reactions?.Count(r => r.Type == ReactionType.Love) ?? 0,
            PrayCount = p.Reactions?.Count(r => r.Type == ReactionType.Pray) ?? 0,
            CommentCount = p.Comments?.Count ?? 0,
            UserReaction = currentUserId != null
                ? p.Reactions?.FirstOrDefault(r => r.UserId == currentUserId)?.Type.ToString()
                : null,
            IsApproved = p.IsApproved,
            ApprovalStatus = GetApprovalStatus(p)
        };
    }
}
