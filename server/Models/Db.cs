/*!************************************************************************
\file   Db.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   25th October 2026
\brief  This file defines Db, the single database context. It lists one
        DbSet per table and sets up the table and column names, keys,
        indexes and relationships that need more than the defaults.

        Registered in Program.cs. Every entity in Models is reached through
        it.
**************************************************************************/
using Microsoft.EntityFrameworkCore;

namespace server.Models
{
    public class Db : DbContext
    {
        public Db(DbContextOptions<Db> options) : base(options) { }

        // one DbSet per table
        public DbSet<Player> Players => Set<Player>();
        public DbSet<Character> Characters => Set<Character>();
        public DbSet<TelemetryEvent> TelemetryEvents => Set<TelemetryEvent>();
        public DbSet<AdminUser> AdminUsers => Set<AdminUser>();
        public DbSet<AdminSession> AdminSessions => Set<AdminSession>();
        public DbSet<ServerKey> ServerKeys => Set<ServerKey>();
        public DbSet<PlayerDataEntry> PlayerData => Set<PlayerDataEntry>();
        public DbSet<PlayerIdentity> PlayerIdentities => Set<PlayerIdentity>();
        public DbSet<PlayerSession> PlayerSessions => Set<PlayerSession>();
        public DbSet<PlayerEmailCode> PlayerEmailCodes => Set<PlayerEmailCode>();
        public DbSet<ServerListing> ServerListings => Set<ServerListing>();
        public DbSet<JoinTicket> JoinTickets => Set<JoinTicket>();

        // admin and player-auth tables follow the tdd conventions: snake_case names, and bigint
        // identity keys where a row has its own key
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<PlayerIdentity>(e =>
            {
                e.ToTable("player_identities", t => t.HasCheckConstraint("ck_player_identities_provider", "provider IN (0, 1, 2)"));
                // (provider, subject) is the key: one device token, email or steam account maps to at most
                // one player, and lookups by credential stay cheap
                e.HasKey(x => new { x.Provider, x.Subject });
                e.Property(x => x.PlayerId).HasColumnName("player_id");
                e.Property(x => x.Provider).HasColumnName("provider");
                e.Property(x => x.Subject).HasColumnName("subject");
                e.Property(x => x.Email).HasColumnName("email");
                e.Property(x => x.PwHash).HasColumnName("pw_hash");
                e.Property(x => x.LinkedAt).HasColumnName("linked_at").HasDefaultValueSql("now()");
                e.Property(x => x.VerifiedAt).HasColumnName("verified_at");
                // at most one email per player, enforced here and not only in the handler
                e.HasIndex(x => x.PlayerId).HasFilter("provider = 1").IsUnique().HasDatabaseName("ux_player_identities_one_email");
                e.HasOne(x => x.Player).WithMany().HasForeignKey(x => x.PlayerId).OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<PlayerSession>(e =>
            {
                e.ToTable("player_sessions");
                e.Property(x => x.Id).HasColumnName("id").UseIdentityAlwaysColumn();
                e.Property(x => x.PlayerId).HasColumnName("player_id");
                e.Property(x => x.TokenHash).HasColumnName("token_hash");
                e.Property(x => x.IssuedAt).HasColumnName("issued_at").HasDefaultValueSql("now()");
                e.Property(x => x.ExpiresAt).HasColumnName("expires_at");
                e.Property(x => x.RevokedAt).HasColumnName("revoked_at");
                e.HasIndex(x => x.TokenHash).IsUnique();
                e.HasIndex(x => x.PlayerId).HasFilter("revoked_at IS NULL");
                e.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId).OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<PlayerEmailCode>(e =>
            {
                e.ToTable("player_email_codes", t => t.HasCheckConstraint("ck_player_email_codes_purpose", "purpose IN (0, 1)"));
                e.Property(x => x.Id).HasColumnName("id").UseIdentityAlwaysColumn();
                e.Property(x => x.PlayerId).HasColumnName("player_id");
                e.Property(x => x.Purpose).HasColumnName("purpose");
                e.Property(x => x.CodeHash).HasColumnName("code_hash");
                e.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("now()");
                e.Property(x => x.ExpiresAt).HasColumnName("expires_at");
                e.Property(x => x.Attempts).HasColumnName("attempts");
                e.Property(x => x.UsedAt).HasColumnName("used_at");
                e.HasIndex(x => new { x.PlayerId, x.Purpose, x.CreatedAt });
                e.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId).OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<PlayerDataEntry>(e =>
            {
                e.ToTable("player_data", t => t.HasCheckConstraint("ck_player_data_tier", "tier IN (0, 1, 2)"));
                // a player has at most one value per key in each tier, and the key is the way in, so it is the primary key
                e.HasKey(x => new { x.PlayerId, x.Tier, x.Key });
                e.Property(x => x.PlayerId).HasColumnName("player_id");
                e.Property(x => x.Tier).HasColumnName("tier");
                e.Property(x => x.Key).HasColumnName("key");
                e.Property(x => x.Value).HasColumnName("value");
                e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
                // goes when the player goes
                e.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId).OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<AdminUser>(e =>
            {
                e.ToTable("admin_users", t => t.HasCheckConstraint("ck_admin_users_role", "role IN (0, 1)"));
                e.Property(x => x.Id).HasColumnName("id").UseIdentityAlwaysColumn();
                e.Property(x => x.Username).HasColumnName("username");
                e.Property(x => x.Email).HasColumnName("email");
                e.Property(x => x.PwHash).HasColumnName("pw_hash");
                e.Property(x => x.Role).HasColumnName("role");
                e.Property(x => x.TotpSecret).HasColumnName("totp_secret");
                e.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("now()");
                e.Property(x => x.CreatedBy).HasColumnName("created_by");
                e.Property(x => x.DisabledAt).HasColumnName("disabled_at");
                e.HasOne<AdminUser>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.NoAction);
            });

            modelBuilder.Entity<AdminSession>(e =>
            {
                e.ToTable("admin_sessions");
                e.Property(x => x.Id).HasColumnName("id").UseIdentityAlwaysColumn();
                e.Property(x => x.AdminId).HasColumnName("admin_id");
                e.Property(x => x.TokenHash).HasColumnName("token_hash");
                e.Property(x => x.Ip).HasColumnName("ip");
                e.Property(x => x.IssuedAt).HasColumnName("issued_at").HasDefaultValueSql("now()");
                e.Property(x => x.ExpiresAt).HasColumnName("expires_at");
                e.Property(x => x.IdleExpiresAt).HasColumnName("idle_expires_at");
                e.Property(x => x.RevokedAt).HasColumnName("revoked_at");
                e.HasIndex(x => x.TokenHash).IsUnique();
                e.HasOne<AdminUser>().WithMany().HasForeignKey(x => x.AdminId).OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<ServerKey>(e =>
            {
                e.ToTable("server_keys");
                e.Property(x => x.Id).HasColumnName("id").UseIdentityAlwaysColumn();
                e.Property(x => x.Name).HasColumnName("name");
                e.Property(x => x.KeySha256).HasColumnName("key_sha256");
                e.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("now()");
                e.Property(x => x.ExpiresAt).HasColumnName("expires_at");
                e.Property(x => x.RevokedAt).HasColumnName("revoked_at");
                e.Property(x => x.LastUsedAt).HasColumnName("last_used_at");
                // looked up by hash on every server call, and no two keys can share one
                e.HasIndex(x => x.KeySha256).IsUnique();
            });

            modelBuilder.Entity<ServerListing>(e =>
            {
                e.ToTable("server_listings", t =>
                {
                    t.HasCheckConstraint("ck_server_listings_ports", "game_port BETWEEN 1 AND 65535 AND query_port BETWEEN 1 AND 65535");
                    t.HasCheckConstraint("ck_server_listings_players", "max_players >= 1 AND players BETWEEN 0 AND max_players");
                    // exactly one owner: a server key (official) or a listing token (community)
                    t.HasCheckConstraint("ck_server_listings_owner", "(server_key_id IS NULL) <> (owner_token_sha256 IS NULL)");
                });
                e.Property(x => x.Id).HasColumnName("id").UseIdentityAlwaysColumn();
                e.Property(x => x.Address).HasColumnName("address");
                e.Property(x => x.GamePort).HasColumnName("game_port");
                e.Property(x => x.QueryPort).HasColumnName("query_port");
                e.Property(x => x.ServerKeyId).HasColumnName("server_key_id");
                e.Property(x => x.OwnerTokenSha256).HasColumnName("owner_token_sha256");
                e.Property(x => x.Name).HasColumnName("name");
                e.Property(x => x.Map).HasColumnName("map");
                e.Property(x => x.Mode).HasColumnName("mode");
                e.Property(x => x.Version).HasColumnName("version");
                e.Property(x => x.Players).HasColumnName("players");
                e.Property(x => x.MaxPlayers).HasColumnName("max_players");
                e.Property(x => x.HasPassword).HasColumnName("has_password");
                e.Property(x => x.Tags).HasColumnName("tags");
                e.Property(x => x.CreatedAt).HasColumnName("created_at");
                e.Property(x => x.LastHeartbeatAt).HasColumnName("last_heartbeat_at");
                e.Property(x => x.LastVerifiedAt).HasColumnName("last_verified_at");
                // a listing is its address and game port: two servers can't both be at one
                e.HasIndex(x => new { x.Address, x.GamePort }).IsUnique();
                // the list and the stale-row cleanup both go by the last heartbeat
                e.HasIndex(x => x.LastHeartbeatAt);
                e.HasOne<ServerKey>().WithMany().HasForeignKey(x => x.ServerKeyId).OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<JoinTicket>(e =>
            {
                e.ToTable("join_tickets");
                e.HasKey(x => x.TicketSha256);
                e.Property(x => x.TicketSha256).HasColumnName("ticket_sha256");
                e.Property(x => x.SessionId).HasColumnName("session_id");
                e.Property(x => x.ListingId).HasColumnName("listing_id");
                e.Property(x => x.ExpiresAt).HasColumnName("expires_at");
                // a player's earlier ticket for the same server is replaced, found by these two. it also serves
                // the session's foreign key, so signing out (or deleting the player) takes their tickets with it
                e.HasIndex(x => new { x.SessionId, x.ListingId });
                // the cleanup of expired tickets
                e.HasIndex(x => x.ExpiresAt);
                e.HasOne<PlayerSession>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
                // removing a listing kills its tickets. a listing that changes owner keeps its id, so that case is
                // handled in ServerBrowserService.Heartbeat instead
                e.HasOne<ServerListing>().WithMany().HasForeignKey(x => x.ListingId).OnDelete(DeleteBehavior.Cascade);
            });
        }
    }
}
