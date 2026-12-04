using Microsoft.EntityFrameworkCore.Migrations;

namespace BandUp.Infrastructure.Persistence.Migrations;

public partial class DetachDeletedReviewHistory : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE vocabulary.review_events ADD COLUMN active_review_item_id uuid;
            UPDATE vocabulary.review_events SET active_review_item_id = review_item_id;

            ALTER TABLE vocabulary.review_events
                DROP CONSTRAINT fk_review_events_review_items_user_id_review_item_id,
                ADD CONSTRAINT review_events_active_review_check CHECK (active_review_item_id = review_item_id),
                ADD CONSTRAINT fk_review_events_review_items_user_id_active_review_item_id
                    FOREIGN KEY (user_id, active_review_item_id) REFERENCES vocabulary.review_items (user_id, id)
                    ON DELETE SET NULL (active_review_item_id);

            CREATE INDEX ix_review_events_user_id_active_review_item_id
                ON vocabulary.review_events (user_id, active_review_item_id);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The original foreign key rejects any detached history and rolls back this downgrade.
        migrationBuilder.Sql("""
            ALTER TABLE vocabulary.review_events
                ADD CONSTRAINT fk_review_events_review_items_user_id_review_item_id
                    FOREIGN KEY (user_id, review_item_id) REFERENCES vocabulary.review_items (user_id, id)
                    ON DELETE RESTRICT,
                DROP CONSTRAINT fk_review_events_review_items_user_id_active_review_item_id,
                DROP CONSTRAINT review_events_active_review_check,
                DROP COLUMN active_review_item_id;
            """);
    }
}
