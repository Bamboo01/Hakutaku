using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace server.Migrations
{
    /// <summary>
    /// The server browser: server_listings (one game server each, by address and game port) and
    /// join_tickets (what a player hands a game server instead of their session token). It only adds
    /// tables, so it changes nothing that's already there.
    /// </summary>
    public partial class AddServerListings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "server_listings",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    address = table.Column<string>(type: "text", nullable: false),
                    game_port = table.Column<int>(type: "integer", nullable: false),
                    query_port = table.Column<int>(type: "integer", nullable: false),
                    server_key_id = table.Column<long>(type: "bigint", nullable: true),
                    owner_token_sha256 = table.Column<byte[]>(type: "bytea", nullable: true),
                    name = table.Column<string>(type: "text", nullable: false),
                    map = table.Column<string>(type: "text", nullable: false),
                    mode = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<string>(type: "text", nullable: false),
                    players = table.Column<int>(type: "integer", nullable: false),
                    max_players = table.Column<int>(type: "integer", nullable: false),
                    has_password = table.Column<bool>(type: "boolean", nullable: false),
                    tags = table.Column<List<string>>(type: "text[]", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_heartbeat_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_verified_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_server_listings", x => x.id);
                    table.CheckConstraint("ck_server_listings_owner", "(server_key_id IS NULL) <> (owner_token_sha256 IS NULL)");
                    table.CheckConstraint("ck_server_listings_players", "max_players >= 1 AND players BETWEEN 0 AND max_players");
                    table.CheckConstraint("ck_server_listings_ports", "game_port BETWEEN 1 AND 65535 AND query_port BETWEEN 1 AND 65535");
                    table.ForeignKey(
                        name: "FK_server_listings_server_keys_server_key_id",
                        column: x => x.server_key_id,
                        principalTable: "server_keys",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "join_tickets",
                columns: table => new
                {
                    ticket_sha256 = table.Column<byte[]>(type: "bytea", nullable: false),
                    session_id = table.Column<long>(type: "bigint", nullable: false),
                    listing_id = table.Column<long>(type: "bigint", nullable: true),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_join_tickets", x => x.ticket_sha256);
                    table.ForeignKey(
                        name: "FK_join_tickets_player_sessions_session_id",
                        column: x => x.session_id,
                        principalTable: "player_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_join_tickets_server_listings_listing_id",
                        column: x => x.listing_id,
                        principalTable: "server_listings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_join_tickets_expires_at",
                table: "join_tickets",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "IX_join_tickets_listing_id",
                table: "join_tickets",
                column: "listing_id");

            migrationBuilder.CreateIndex(
                name: "IX_join_tickets_session_id_listing_id",
                table: "join_tickets",
                columns: new[] { "session_id", "listing_id" });

            migrationBuilder.CreateIndex(
                name: "IX_server_listings_address_game_port",
                table: "server_listings",
                columns: new[] { "address", "game_port" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_server_listings_last_heartbeat_at",
                table: "server_listings",
                column: "last_heartbeat_at");

            migrationBuilder.CreateIndex(
                name: "IX_server_listings_server_key_id",
                table: "server_listings",
                column: "server_key_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "join_tickets");

            migrationBuilder.DropTable(
                name: "server_listings");
        }
    }
}
