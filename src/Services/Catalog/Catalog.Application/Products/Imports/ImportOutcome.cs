namespace Catalog.Application.Products.Imports;

/// <summary>What became of one record of an import (ADR-362).</summary>
public enum ImportOutcome
{
    Created,
    Updated,
    Unchanged,
    Refused
}
