using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LoreTest.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAzureDevOpsIntegration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AzureDevOpsProject",
                table: "TestProjects",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AzureDevOpsReference",
                table: "TestProjects",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AzureDevOpsWorkItemType",
                table: "TestProjects",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "IssueTracker",
                table: "TestProjects",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "AzureDevOpsBugReference",
                table: "Bugs",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AzureDevOpsProject",
                table: "Bugs",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AzureDevOpsAuthType",
                table: "AppSettings",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "AzureDevOpsClientId",
                table: "AppSettings",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AzureDevOpsClientSecret",
                table: "AppSettings",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AzureDevOpsDefaultProject",
                table: "AppSettings",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AzureDevOpsDefaultWorkItemType",
                table: "AppSettings",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "AzureDevOpsEnabled",
                table: "AppSettings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "AzureDevOpsOrganizationUrl",
                table: "AppSettings",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AzureDevOpsPat",
                table: "AppSettings",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AzureDevOpsTenantId",
                table: "AppSettings",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "JiraEnabled",
                table: "AppSettings",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AzureDevOpsProject",
                table: "TestProjects");

            migrationBuilder.DropColumn(
                name: "AzureDevOpsReference",
                table: "TestProjects");

            migrationBuilder.DropColumn(
                name: "AzureDevOpsWorkItemType",
                table: "TestProjects");

            migrationBuilder.DropColumn(
                name: "IssueTracker",
                table: "TestProjects");

            migrationBuilder.DropColumn(
                name: "AzureDevOpsBugReference",
                table: "Bugs");

            migrationBuilder.DropColumn(
                name: "AzureDevOpsProject",
                table: "Bugs");

            migrationBuilder.DropColumn(
                name: "AzureDevOpsAuthType",
                table: "AppSettings");

            migrationBuilder.DropColumn(
                name: "AzureDevOpsClientId",
                table: "AppSettings");

            migrationBuilder.DropColumn(
                name: "AzureDevOpsClientSecret",
                table: "AppSettings");

            migrationBuilder.DropColumn(
                name: "AzureDevOpsDefaultProject",
                table: "AppSettings");

            migrationBuilder.DropColumn(
                name: "AzureDevOpsDefaultWorkItemType",
                table: "AppSettings");

            migrationBuilder.DropColumn(
                name: "AzureDevOpsEnabled",
                table: "AppSettings");

            migrationBuilder.DropColumn(
                name: "AzureDevOpsOrganizationUrl",
                table: "AppSettings");

            migrationBuilder.DropColumn(
                name: "AzureDevOpsPat",
                table: "AppSettings");

            migrationBuilder.DropColumn(
                name: "AzureDevOpsTenantId",
                table: "AppSettings");

            migrationBuilder.DropColumn(
                name: "JiraEnabled",
                table: "AppSettings");
        }
    }
}
