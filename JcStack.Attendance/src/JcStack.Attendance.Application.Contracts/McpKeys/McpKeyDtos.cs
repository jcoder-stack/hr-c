using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.McpKeys;

[Serializable]
public class McpKeyDto : EntityDto<Guid>
{
    public Guid UserId { get; set; }

    /// <summary>只在管理员列表里填。</summary>
    public string? OwnerName { get; set; }
    public string Name { get; set; } = null!;
    public string Prefix { get; set; } = null!;
    public DateTime CreationTime { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public DateTime? RevokedAt { get; set; }

    /// <summary>按服务端当前时间算好，前端不自己比时间。</summary>
    public McpKeyStatus Status { get; set; }
}

[Serializable]
public class MyMcpKeyListDto
{
    public List<McpKeyDto> Items { get; set; } = new();
    public int MaxPerUser { get; set; }
}

[Serializable]
public class CreateMcpKeyDto
{
    [Required]
    [StringLength(AttendanceConsts.MaxNameLength)]
    public string Name { get; set; } = null!;

    /// <summary>为空即永不过期。</summary>
    public DateTime? ExpiresAt { get; set; }
}

[Serializable]
public class CreatedMcpKeyDto
{
    public McpKeyDto Key { get; set; } = null!;

    /// <summary>密钥明文，只在这一次返回。</summary>
    public string PlainKey { get; set; } = null!;
}

[Serializable]
public class GetMcpKeyListInput : PagedResultRequestDto
{
    public Guid? UserId { get; set; }
}
