using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed class StockFlowDb(DbContextOptions<StockFlowDb> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<RoleGrant> RoleGrants => Set<RoleGrant>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductImage> ProductImages => Set<ProductImage>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Brand> Brands => Set<Brand>();
    public DbSet<Unit> Units => Set<Unit>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<Partner> Partners => Set<Partner>();
    public DbSet<Inventory> Inventory => Set<Inventory>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<TradeOrder> Orders => Set<TradeOrder>();
    public DbSet<TradeLine> OrderLines => Set<TradeLine>();
    public DbSet<Posting> Postings => Set<Posting>();
    public DbSet<PostingLine> PostingLines => Set<PostingLine>();
    public DbSet<AccountEntry> Ledger => Set<AccountEntry>();
    public DbSet<AccountDocument> AccountDocuments => Set<AccountDocument>();
    public DbSet<AccountActivity> AccountActivity => Set<AccountActivity>();
    public DbSet<Transfer> Transfers => Set<Transfer>();
    public DbSet<TransferLine> TransferLines => Set<TransferLine>();
    public DbSet<StockCount> Counts => Set<StockCount>();
    public DbSet<CountLine> CountLines => Set<CountLine>();
    public DbSet<Operation> Operations => Set<Operation>();
    public DbSet<AuditEvent> AuditLog => Set<AuditEvent>();
    public DbSet<CompanySettings> Settings => Set<CompanySettings>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationRead> NotificationReads => Set<NotificationRead>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configuration)
    {
        configuration.Properties<decimal>().HavePrecision(28, 6);
        configuration.Properties<string>().HaveMaxLength(500);
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        var user = model.Entity<User>();
        user.Property(x => x.Username).HasMaxLength(96);
        user.Property(x => x.Email).HasMaxLength(254);
        user.HasIndex(x => x.Username).IsUnique();
        user.HasIndex(x => x.Email).IsUnique();
        model.Entity<RoleGrant>().HasKey(x => new { x.Role, x.Permission });

        var product = model.Entity<Product>();
        product.Property(x => x.Code).HasMaxLength(64);
        product.Property(x => x.Sku).HasMaxLength(64);
        product.Property(x => x.Barcode).HasMaxLength(96);
        product.HasIndex(x => x.Code).IsUnique();
        product.HasIndex(x => x.Sku).IsUnique();
        product.HasIndex(x => x.Barcode).IsUnique();
        product.HasIndex(x => new { x.Name, x.Id });
        model.Entity<ProductImage>().HasKey(x => x.ProductId);
        Link<ProductImage, Product>(model, nameof(ProductImage.ProductId));
        Link<Product, Category>(model, nameof(Product.CategoryId));
        Link<Product, Brand>(model, nameof(Product.BrandId));
        Link<Product, Unit>(model, nameof(Product.UnitId));

        model.Entity<Category>().HasIndex(x => x.Code).IsUnique();
        Link<Category, Category>(model, nameof(Category.ParentId));
        model.Entity<Brand>().HasIndex(x => x.Name).IsUnique();
        model.Entity<Unit>().HasIndex(x => x.Name).IsUnique();
        model.Entity<Unit>().Property(x => x.FactorToBase).HasDefaultValue(1m);
        Link<Unit, Unit>(model, nameof(Unit.BaseUnitId));
        model.Entity<Warehouse>().HasIndex(x => x.Code).IsUnique();
        Link<Warehouse, User>(model, nameof(Warehouse.ManagerId));
        model.Entity<Partner>().HasIndex(x => new { x.Type, x.Code }).IsUnique();
        model.Entity<Partner>().Property(x => x.Code).HasMaxLength(64);
        model.Entity<Partner>().Property(x => x.PaymentTermsDays).HasDefaultValue(30).HasSentinel(-1);
        model.Entity<Partner>().Property(x => x.CreditCurrency).HasDefaultValue("TRY");

        var inventory = model.Entity<Inventory>();
        inventory.HasKey(x => new { x.ProductId, x.WarehouseId });
        inventory.Property(x => x.RowVersion).IsRowVersion();
        inventory.Ignore(x => x.Available);
        inventory.ToTable(t => t.HasCheckConstraint("CK_Inventory_Valid",
            "[QuantityOnHand] >= 0 AND [ReservedQuantity] >= 0 AND [ReservedQuantity] <= [QuantityOnHand] AND [AverageUnitCost] >= 0"));
        Link<Inventory, Product>(model, nameof(Domain.Inventory.ProductId));
        Link<Inventory, Warehouse>(model, nameof(Domain.Inventory.WarehouseId));

        model.Entity<StockMovement>().HasIndex(x => new { x.ProductId, x.WarehouseId, x.CreatedAtUtc });
        model.Entity<StockMovement>().HasIndex(x => new { x.Type, x.CreatedAtUtc });
        model.Entity<StockMovement>().HasIndex(x => new { x.CreatedAtUtc, x.Id }).IsDescending(true, false)
            .IncludeProperties(x => new { x.ProductId, x.WarehouseId, x.Quantity, x.Type });
        Link<StockMovement, Product>(model, nameof(StockMovement.ProductId));
        Link<StockMovement, Warehouse>(model, nameof(StockMovement.WarehouseId));
        Link<StockMovement, User>(model, nameof(StockMovement.ActorId));

        model.Entity<TradeOrder>().Property(x => x.Currency).HasMaxLength(3).IsUnicode(false);
        model.Entity<TradeOrder>().HasAlternateKey(x => new { x.Id, x.PartnerId, x.Currency });
        model.Entity<TradeOrder>().HasIndex(x => x.Number).IsUnique();
        model.Entity<TradeOrder>().HasIndex(x => new { x.Kind, x.CreatedAtUtc });
        Link<TradeOrder, Partner>(model, nameof(TradeOrder.PartnerId));
        Link<TradeOrder, Warehouse>(model, nameof(TradeOrder.WarehouseId));
        Link<TradeOrder, User>(model, nameof(TradeOrder.ActorId));
        model.Entity<TradeOrder>().HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        Link<TradeLine, Product>(model, nameof(TradeLine.ProductId));
        model.Entity<TradeLine>().HasAlternateKey(x => new { x.Id, x.OrderId });
        model.Entity<TradeLine>().ToTable(t => t.HasCheckConstraint("CK_TradeLine_Quantity",
            "[Quantity] > 0 AND [Posted] BETWEEN 0 AND [Quantity] AND [Returned] BETWEEN 0 AND [Posted]"));

        Link<Posting, TradeOrder>(model, nameof(Posting.OrderId));
        Link<Posting, User>(model, nameof(Posting.ActorId));
        model.Entity<Posting>().HasIndex(x => new { x.Kind, x.CreatedAtUtc });
        var posting = model.Entity<Posting>();
        posting.HasAlternateKey(x => new { x.Id, x.OrderId });
        posting.HasIndex(x => x.ReversesPostingId).IsUnique();
        posting.HasOne<Posting>().WithMany().HasForeignKey(x => new { x.ReversesPostingId, x.OrderId })
            .HasPrincipalKey(x => new { x.Id, x.OrderId }).OnDelete(DeleteBehavior.Restrict);
        posting.HasMany(x => x.Lines).WithOne().HasForeignKey(x => new { x.PostingId, x.OrderId })
            .HasPrincipalKey(x => new { x.Id, x.OrderId }).OnDelete(DeleteBehavior.Restrict);
        posting.ToTable(t => t.HasCheckConstraint("CK_Posting_Amount", "[Amount] >= 0"));
        var postingLine = model.Entity<PostingLine>();
        postingLine.HasAlternateKey(x => new { x.Id, x.OrderLineId, x.OrderId });
        postingLine.HasOne<TradeLine>().WithMany().HasForeignKey(x => new { x.OrderLineId, x.OrderId })
            .HasPrincipalKey(x => new { x.Id, x.OrderId }).OnDelete(DeleteBehavior.Restrict);
        postingLine.HasOne<PostingLine>().WithMany().HasForeignKey(x => new { x.OriginalLineId, x.OrderLineId, x.OrderId })
            .HasPrincipalKey(x => new { x.Id, x.OrderLineId, x.OrderId }).OnDelete(DeleteBehavior.Restrict);
        postingLine.ToTable(t => t.HasCheckConstraint("CK_PostingLine_Amount", "[Quantity] > 0 AND [UnitCost] >= 0 AND [Net] >= 0 AND [Tax] >= 0"));
        var ledger = model.Entity<AccountEntry>();
        ledger.Property(x => x.Currency).HasMaxLength(3).IsUnicode(false);
        ledger.HasOne<Posting>().WithMany().HasForeignKey(x => new { x.PostingId, x.OrderId })
            .HasPrincipalKey(x => new { x.Id, x.OrderId }).OnDelete(DeleteBehavior.Restrict);
        ledger.HasOne<TradeOrder>().WithMany().HasForeignKey(x => new { x.OrderId, x.PartnerId, x.Currency })
            .HasPrincipalKey(x => new { x.Id, x.PartnerId, x.Currency }).OnDelete(DeleteBehavior.Restrict);
        model.Entity<AccountEntry>().HasIndex(x => x.PostingId).IsUnique();
        model.Entity<AccountEntry>().HasIndex(x => new { x.PartnerId, x.Currency, x.CreatedAtUtc });
        var accountDocument = model.Entity<AccountDocument>();
        accountDocument.Property(x => x.Currency).HasMaxLength(3).IsUnicode(false);
        accountDocument.HasIndex(x => x.Number).IsUnique();
        accountDocument.HasIndex(x => new { x.PartnerId, x.Currency }).IsUnique().HasFilter("[Kind] = 0");
        accountDocument.HasIndex(x => new { x.PartnerId, x.Currency, x.CreatedAtUtc });
        accountDocument.ToTable(t => t.HasCheckConstraint("CK_AccountDocument_Valid", "[Kind] IN (0, 1) AND [Amount] <> 0"));
        Link<AccountDocument, Partner>(model, nameof(AccountDocument.PartnerId));
        Link<AccountDocument, User>(model, nameof(AccountDocument.ActorId));
        model.Entity<AccountActivity>().HasNoKey().ToView("AccountActivity");

        model.Entity<Transfer>().HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.TransferId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Transfer>().ToTable(t => t.HasCheckConstraint("CK_Transfer_DifferentWarehouses", "[SourceId] <> [DestinationId]"));
        Link<Transfer, Warehouse>(model, nameof(Transfer.SourceId));
        Link<Transfer, Warehouse>(model, nameof(Transfer.DestinationId));
        Link<TransferLine, Product>(model, nameof(TransferLine.ProductId));
        model.Entity<StockCount>().HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.CountId).OnDelete(DeleteBehavior.Restrict);
        Link<StockCount, Warehouse>(model, nameof(StockCount.WarehouseId));
        Link<CountLine, Product>(model, nameof(CountLine.ProductId));
        model.Entity<CountLine>().HasIndex(x => new { x.CountId, x.ProductId }).IsUnique();

        Link<CompanySettings, Warehouse>(model, nameof(CompanySettings.DefaultWarehouseId));
        model.Entity<CompanySettings>().Property(x => x.LowStockNotices).HasDefaultValue(true).HasSentinel(true);
        Link<Operation, User>(model, nameof(Operation.ActorId));
        Link<AuditEvent, User>(model, nameof(AuditEvent.UserId));
        model.Entity<AuditEvent>().HasIndex(x => x.CreatedAtUtc);
        model.Entity<Notification>().HasIndex(x => new { x.Kind, x.ReferenceId }).IsUnique();
        Link<Notification, Product>(model, nameof(Notification.ProductId));
        Link<Notification, Warehouse>(model, nameof(Notification.WarehouseId));
        model.Entity<NotificationRead>().HasKey(x => new { x.NotificationId, x.UserId });
        Link<NotificationRead, Notification>(model, nameof(NotificationRead.NotificationId));
        Link<NotificationRead, User>(model, nameof(NotificationRead.UserId));
    }

    private static void Link<T, TTarget>(ModelBuilder model, string property)
        where T : class where TTarget : class =>
        model.Entity<T>().HasOne<TTarget>().WithMany().HasForeignKey(property).OnDelete(DeleteBehavior.Restrict);

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        CheckHistory();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        CheckHistory();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    private void CheckHistory()
    {
        if (ChangeTracker.Entries().Any(entry =>
            (entry.State is EntityState.Modified or EntityState.Deleted) &&
            entry.Entity is StockMovement or AccountEntry or AccountDocument or AuditEvent or Posting or PostingLine or Operation))
            throw new BusinessRuleException("Posted history requires a corrective transaction.");
    }
}

public sealed class StockFlowDbFactory : IDesignTimeDbContextFactory<StockFlowDb>
{
    public StockFlowDb CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<StockFlowDb>()
        .UseSqlServer(Environment.GetEnvironmentVariable("STOCKFLOW_SQL")
            ?? "Server=(localdb)\\MSSQLLocalDB;Database=StockFlow;Integrated Security=True;Encrypt=True;TrustServerCertificate=True")
        .Options);
}
