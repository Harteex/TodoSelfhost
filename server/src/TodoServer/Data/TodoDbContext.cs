using Microsoft.EntityFrameworkCore;

namespace TodoServer.Data;

public sealed class TodoDbContext(DbContextOptions<TodoDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<AuthCode> AuthCodes => Set<AuthCode>();
    public DbSet<Token> Tokens => Set<Token>();
    public DbSet<SyncItem> Items => Set<SyncItem>();
    public DbSet<Tombstone> Tombstones => Set<Tombstone>();
    public DbSet<UserSetting> Settings => Set<UserSetting>();
    public DbSet<ServerInfo> ServerInfo => Set<ServerInfo>();
    public DbSet<SharedFolder> SharedFolders => Set<SharedFolder>();
    public DbSet<SharedFolderMember> SharedFolderMembers => Set<SharedFolderMember>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>(e =>
        {
            e.HasIndex(u => u.UserId).IsUnique();
            e.HasIndex(u => u.Username).IsUnique();
        });

        b.Entity<AuthCode>(e =>
        {
            e.HasKey(c => c.CodeHash);
            e.HasOne(c => c.User).WithMany().HasForeignKey(c => c.UserPk).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Token>(e =>
        {
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.HasOne(t => t.User).WithMany().HasForeignKey(t => t.UserPk).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Token>().WithMany().HasForeignKey(t => t.ParentId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SyncItem>(e =>
        {
            e.HasKey(i => i.Pk);
            e.HasIndex(i => new { i.UserPk, i.Kind, i.ItemId }).IsUnique();
            e.HasIndex(i => new { i.UserPk, i.Kind, i.FolderId, i.Seq });
            e.HasIndex(i => i.ShareKey);
            e.HasOne<User>().WithMany().HasForeignKey(i => i.UserPk).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SharedFolder>(e =>
        {
            e.HasKey(s => s.Pk);
            e.HasIndex(s => s.Token).IsUnique();
            e.HasOne<User>().WithMany().HasForeignKey(s => s.OwnerUserPk).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SharedFolderMember>(e =>
        {
            e.HasKey(m => new { m.SharedFolderPk, m.UserPk });
            e.HasIndex(m => new { m.UserPk, m.FolderId }).IsUnique();
            e.HasOne<SharedFolder>().WithMany().HasForeignKey(m => m.SharedFolderPk).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(m => m.UserPk).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Tombstone>(e =>
        {
            e.HasKey(t => t.Pk);
            e.HasIndex(t => new { t.UserPk, t.Kind, t.FolderId, t.Seq });
            e.HasOne<User>().WithMany().HasForeignKey(t => t.UserPk).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ServerInfo>(e => e.HasKey(s => s.Key));

        b.Entity<UserSetting>(e =>
        {
            e.HasKey(s => new { s.UserPk, s.Key });
            e.HasOne<User>().WithMany().HasForeignKey(s => s.UserPk).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
