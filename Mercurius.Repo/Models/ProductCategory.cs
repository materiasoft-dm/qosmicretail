using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace Mercurius.Repo.Models;

public partial class ProductCategory : ITenantScoped
{
    [Key]
    public int Id { get; set; }

    public int TenantId { get; set; }

    [Required]
public string Name { get; set; }
public string? Description { get; set; }
public DateTime CreatedDate { get; set; }

    public Guid CreatedBy { get; set; }
public DateTime? UpdatedDate { get; set; }

    public Guid? UpdatedBy { get; set; }

    public bool IsActive { get; set; }

    // Where the items in this category are usually bought. An item that comes from somewhere else has its own (Product.SupplierId).
    public int? SupplierId { get; set; }
public virtual Supplier? Supplier { get; set; }
public virtual ICollection<Product> Products { get; set; } = new List<Product>();
}
