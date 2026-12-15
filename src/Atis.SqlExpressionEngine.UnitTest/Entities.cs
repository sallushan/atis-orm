using Atis.Orm.Annotations;
using Atis.SqlExpressionEngine.UnitTest.Metadata;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq.Expressions;

namespace Atis.SqlExpressionEngine.UnitTest
{
    [DbTable]
    public class Student
    {
        public string StudentId { get; set; }
        public string Name { get; set; }
        public string Address { get; set; }
        public int? Age { get; set; }

        public DateTime AdmissionDate { get; set; }
        public DateTime RecordCreateDate { get; set; }
        public DateTime? RecordUpdateDate { get; set; }
        public string StudentType { get; set; }
        public string CountryID { get; set; }

        public bool? HasScholarship { get; set; }
    }

    [DbTable]
    public class StudentExtension : Student
    {
        public bool IsDeleted { get; set; }
    }

    [DbTable]
    class StudentAttendance
    {
        public Guid RowID { get; set; }
        public string StudentId { get; set; }
        public DateTime? AttendanceDate { get; set; }
        public TimeSpan? TimeIn { get; set; }
        public TimeSpan? TimeOut { get; set; }
    }


    [DbTable]
    public class StudentGrade
    {
        public string RowId { get; set; }
        public string StudentId { get; set; }
        public string Grade { get; set; }

        [NavigationProperty(NavigationType.ToParent, typeof(StudentWithStudentGradeRelation))]
        public Student? NavParentStudent { get; set; }
        [NavigationProperty(NavigationType.ToChildren, typeof(StudentGradeWithStudentGradeDetailRelation))]
        public IQueryable<StudentGradeDetail>? NavStudentGradeDetails { get; set; }
    }

    [DbTable]
    public class StudentGradeDetail
    {
        public string RowId { get; set; }
        public string StudentGradeRowId { get; set; }
        public string SubjectId { get; set; }
        public int? MarksGained { get; set; }
        public int? TotalMarks { get; set; }
    }

    [DbTable]
    public class ItemBase
    {
        public string ItemId { get; set; }
        public string ItemDescription { get; set; }
        [NavigationProperty(NavigationType.ToSingleChild, typeof(ItemBaseWithItemMoreInfoRelation))]
        public Func<ItemMoreInfo> NavItemMoreInfo { get; set; }
        [NavigationProperty(NavigationType.ToSingleChild, typeof(ItemBaseWithItemExtensionRelation))]
        public Func<ItemExtension> NavItemExt { get; set; }
    }

    [DbTable]
    public class ItemExtension
    {
        public string ItemId { get; set; }
        public decimal? UnitPrice { get; set; }
        [NavigationProperty(NavigationType.ToParent, typeof(ItemBaseWithItemExtensionRelation))]
        public Func<ItemBase>? NavItemBase { get; set; }
        [NavigationProperty(NavigationType.ToChildren, typeof(ItemExtensionWithItemPartRelation))]
        public IQueryable<ItemPart> NavParts { get; set; }

        [NavigationProperty(NavigationType.ToSingleChild, typeof(ItemWithFirstPartRelation))]
        public Func<ItemPart> NavFirstPart { get; set; }
    }

    [DbTable]
    public class ItemPart
    {
        public Guid RowId { get; set; }
        public string ItemId { get; set; }
        public string PartNumber { get; set; }
    }

    [DbTable]
    public class ItemMoreInfo
    {
        public string ItemId { get; set; }
        public string TrackingType { get; set; }
    }

    [DbTable]
    public class Equipment
    {
        public string EquipId { get; set; }
        public string Model { get; set; }
        public string ItemId { get; set; }

        [NavigationProperty(NavigationType.ToParentOptional, typeof(ItemExtensionWithEquipmentRelation))]
        public Func<ItemExtension>? NavItem { get; set; }
    }

    [DbTable]
    public class Component
    {
        public string CompId { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string EquipId { get; set; }
        public string ItemId { get; set; }
        [NavigationProperty(NavigationType.ToParent, typeof(ItemExtensionWithComponentRelation))]
        public ItemExtension? NavItem { get; set; }
    }


    public interface IFullName
    {
        string CalcFullName { get; }
    }

    [DbTable]
    public class Employee : IFullName
    {
        public Guid RowId { get; set; }
        public string EmployeeId { get; set; }
        public string Name { get; set; }
        public string Department { get; set; }
        public string ManagerId { get; set; }

        [NavigationProperty(NavigationType.ToChildren, typeof(EmployeeWithEmployeeDegreeRelation))]
        public IQueryable<EmployeeDegree> NavDegrees { get; set; }

        [NavigationProperty(NavigationType.ToChildren, typeof(EmployeeWithEmployeeOnManagerIdRelation))]
        public IQueryable<Employee> NavSubOrdinates { get; set; }
        [NavigationLink(NavigationType.ToParent, nameof(Employee.EmployeeId), nameof(Employee.ManagerId))]
        public Func<Employee> NavManager { get; set; }
        [NavigationProperty(NavigationType.ToChildren, typeof(EmployeeWithEmployeeOnChildrenGrandchildRecursiveRelation))]
        public IQueryable<EmployeeWithTopManagerDto> NavNestedChildren { get; set; }

        [CalculatedProperty(nameof(CalcFullNameExpression))]
        public string CalcFullName => CalcFullNameCompiled(this);
        public static readonly Expression<Func<Employee, string>> CalcFullNameExpression = e => e.Name;
        public static readonly Func<Employee, string> CalcFullNameCompiled = CalcFullNameExpression.Compile();
    }

    [DbTable]
    public class EmployeeExtension : Employee
    {
        public string Designation { get; set; } = null!;
    }

    [DbTable]
    public class EmployeeDegree
    {
        public Guid RowId { get; set; }
        public string EmployeeId { get; set; }
        public string Degree { get; set; }
        public string University { get; set; }
        //[NavigationProperty(NavigationType.ToChildren, typeof(EmployeeDegreeWithMarksheetRelation))]
        [NavigationLink(NavigationType.ToChildren, nameof(EmployeeDegree.RowId), nameof(Marksheet.EmployeeDegreeRowId))]
        public IQueryable<Marksheet> NavMarksheets { get; set; }
        [NavigationLink(NavigationType.ToParent, nameof(Employee.EmployeeId), nameof(EmployeeDegree.EmployeeId))]
        public Func<Employee> NavEmployee { get; set; }
    }

    [DbTable]
    public class Marksheet
    {
        public Guid RowId { get; set; }
        public Guid EmployeeDegreeRowId { get; set; }
        public string Course { get; set; }
        public int? TotalMarks { get; set; }
        public int? MarksGained { get; set; }
        public string Grade { get; set; }


        [CalculatedProperty(nameof(CalcPercentageExpression))]
        public decimal? CalcPercentage => CalcPercentageCompiled(this);


        public static readonly Expression<Func<Marksheet, decimal?>> CalcPercentageExpression = 
            m => m.TotalMarks > 0 ? m.MarksGained / m.TotalMarks * 100.0m : 0;


        public static readonly Func<Marksheet, decimal?> CalcPercentageCompiled = CalcPercentageExpression.Compile();
    }

    [DbTable]
    public class Customer
    {
        public Guid RowId { get; set; }
        public string CustomerId { get; set; }
        public string CustomerName { get; set; }
        public string Address { get; set; }
        public string Status { get; set; }
        [NavigationProperty(NavigationType.ToChildren, typeof(CustomerWithInvoiceRelation))]
        public IQueryable<Invoice> NavInvoices { get; set; }
    }

    [DbTable]
    public class Invoice
    {
        public Guid RowId { get; set; }
        public string InvoiceId { get; set; }
        public DateTime? InvoiceDate { get; set; }
        public string Description { get; set; }
        public Guid CustomerId { get; set; }
        public DateTime? DueDate { get; set; }

        [CalculatedProperty(nameof(CalcInvoiceTotalExpression))]
        public decimal? CalcInvoiceTotal => CalcInvoiceTotalCompiled(this);
        public static readonly Expression<Func<Invoice, decimal?>> CalcInvoiceTotalExpression = i => i.NavLines.Sum(l => l.LineTotal);
        public static readonly Func<Invoice, decimal?> CalcInvoiceTotalCompiled = CalcInvoiceTotalExpression.Compile();

        //[CalculatedProperty(nameof(CalcFirstLineExpression))]
        //public InvoiceDetail? CalcFirstLine => CalcFirstLineCompiled(this).FirstOrDefault();
        //public static readonly Expression<Func<Invoice, IQueryable<InvoiceDetail>>> CalcFirstLineExpression = i => i.NavLines.Top(1);
        //public static readonly Func<Invoice, IQueryable<InvoiceDetail>> CalcFirstLineCompiled = CalcFirstLineExpression.Compile();

        [NavigationProperty(NavigationType.ToParent, typeof(CustomerWithInvoiceRelation))]
        public Func<Customer> NavCustomer { get; set; }
        [NavigationProperty(NavigationType.ToChildren, typeof(InvoiceWithInvoiceDetailRelation))]
        public IQueryable<InvoiceDetail> NavLines { get; set; }

        [NavigationProperty(NavigationType.ToSingleChild, typeof(InvoiceWithInvoiceDetailFirstLineRelation))]
        public Func<InvoiceDetail> NavFirstLine { get; set; }

        [NavigationProperty(NavigationType.ToSingleChild, typeof(InvoiceWithInvoiceDetailTop2LinesRelation))]
        public Func<InvoiceDetail> NavTop2Lines { get; set; }
    }

    [DbTable]
    public class InvoiceDetail
    {
        public Guid RowId { get; set; }
        public Guid InvoiceId { get; set; }
        public string ItemId { get; set; }
        public decimal? UnitPrice { get; set; }
        public int? Quantity { get; set; }
        public decimal? LineTotal { get; set; }

        [NavigationProperty(NavigationType.ToParent, typeof(InvoiceWithInvoiceDetailRelation))]
        public Func<Invoice> NavInvoice { get; set; }

        [NavigationLink(NavigationType.ToParent, nameof(ItemBase.ItemId), nameof(InvoiceDetail.ItemId))]
        public Func<ItemBase> NavItem { get; set; }
    }

    [DbTable]
    public class ItemInventoryTransaction
    {
        public Guid RowId { get; set; }
        public string TransactionId { get; set; }
        public DateTime TransactionDate { get; set; }
        public string ItemId { get; set; }
        public string Unit { get; set; }
        public string Comments { get; set; }

        public IQueryable<ItemInventoryTransactionDetail> NavDetailLines { get; set; }

        [NavigationProperty(NavigationType.ToSingleChild, typeof(ItemInventoryTransactionWithInventoryTransactionSummaryRelation))]
        public Func<ItemInventoryTransactionSummary> NavSummaryLine { get; set; }
    }

    [DbTable]
    public class ItemInventoryTransactionDetail
    {
        public Guid RowId { get; set; }
        public Guid TransactionRowId { get; set; }      // FK
        public string Bin { get; set; }
        public decimal CapturedQty { get; set; }
        public decimal NewQty { get; set; }
        // Captured Line, New Line
        public string LineStatus { get; set; }

        [CalculatedProperty(nameof(CalcQtyGainedExpression))]
        public decimal CalcQtyGained => CalcQtyGainedCompiled(this);
        public static readonly Expression<Func<ItemInventoryTransactionDetail, decimal>> CalcQtyGainedExpression = d => d.NewQty > d.CapturedQty ? d.NewQty - d.CapturedQty : 0;
        public static readonly Func<ItemInventoryTransactionDetail, decimal> CalcQtyGainedCompiled = CalcQtyGainedExpression.Compile();

        [CalculatedProperty(nameof(CalcQtyLostExpression))]
        public decimal CalcQtyLost => CalcQtyLostCompiled(this);
        public static readonly Expression<Func<ItemInventoryTransactionDetail, decimal>> CalcQtyLostExpression = d => d.CapturedQty > d.NewQty ? d.CapturedQty - d.NewQty : 0;
        public static readonly Func<ItemInventoryTransactionDetail, decimal> CalcQtyLostCompiled = CalcQtyLostExpression.Compile();

        [NavigationLink(NavigationType.ToParent, nameof(ItemInventoryTransaction.RowId), nameof(ItemInventoryTransactionDetail.TransactionRowId))]
        public Func<ItemInventoryTransaction> NavParentTransaction { get; set; }
    }

    [DbTable]
    public class ItemInventoryTransactionSummary
    {
        public Guid TransactionRowId { get; set; }
        public decimal TotalCapturedQty { get; set; }
        public decimal TotalQtyLost { get; set; }
        public decimal TotalQtyGained { get; set; }
    }

    public interface IModelWithItem
    {
        Func<ItemBase> NavItem { get; set; }
    }

    public interface IModelWithSerial
    {
        string SerialNumber { get; set; }
    }


    [DbTable]
    public class Asset : IModelWithItem, IModelWithSerial
    {
        public Guid RowId { get; set; }
        public string Description { get; set; }
        public string ItemId { get; set; }
        public string SerialNumber { get; set; }
        [NavigationLink(NavigationType.ToParent, nameof(ItemBase.ItemId), nameof(Asset.ItemId))]
        public Func<ItemBase> NavItem { get; set; }
    }

    [DbTable]
    public class Order
    {
        public string OrderID { get; set; }
        public string CustomerId { get; set; }
        public DateTime OrderDate { get; set; }
    }

    [DbTable]
    public class OrderDetail
    {
        public string OrderID { get; set; }
        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }

    }

    [DbTable]
    public class BenchStock_Requisition
    {
        public string DOC_NUM { get; set; }
        public string Trans_DODAAC { get; set; }
        public string Req_PID { get; set; }
        public int Req_Julian { get; set; }
        public int Req_Seq { get; set; }
        public string DocNumDisplay { get; set; }
        public string Status { get; set; }
        public DateTime? SubmittedOn { get; set; }
        public string SubmittedBy { get; set; }
        public string SubmittedByPID { get; set; }
        public DateTime? IssuedOn { get; set; }
        public string IssuedBy { get; set; }
        public string IssuedByPID { get; set; }
        public string Remarks { get; set; }
        public string CreatedByPID { get; set; }
        public string UpdatedByPID { get; set; }
    }

    [DbTable]
    public class BenchStock_RequisitionLine
    {
        public Guid RowID { get; set; }
        public string BenchStockDocNum { get; set; }
        public string ITEMNMBR { get; set; }
        public string PartNumber { get; set; }
        public int? QtyRequested { get; set; }
        public int? QtyIssued { get; set; }
        public string BSTK_UI { get; set; }
        public int? PD { get; set; }
        public string DMD { get; set; }
        public string JustCodeType { get; set; }
        public string JustCode { get; set; }
        public string Status { get; set; }
        public string IssueDocNum { get; set; }
        public int? IssueDocNumJulian { get; set; }
        public string PBN { get; set; }
        public string UIC { get; set; }
        public string Nomenclature { get; set; }
        public int? QtyAvailable { get; set; }
        public string Bin { get; set; }
        public string BenchStockDocNum_Display { get; set; }
        public string BenchStockDoc_Status { get; set; }
    }

    [DbTable]
    public class SiteBase 
    {
        public System.String LOCNCODE { get; set; }
        public System.String LOCNDSCR { get; set; }
        public System.String ADDRESS1 { get; set; }
        public System.String ADDRESS2 { get; set; }
        public System.String ADDRESS3 { get; set; }
        public System.String CITY { get; set; }
        public System.String STATE { get; set; }
        public System.String ZIPCODE { get; set; }
        public System.String COUNTRY { get; set; }
        public System.String PHONE1 { get; set; }
        public System.String PHONE2 { get; set; }
        public System.String PHONE3 { get; set; }
        public System.String FAXNUMBR { get; set; }
    }

    [DbTable]
    public partial class MSTR_PID
    {
        public System.String PID { get; set; }
        public System.String FNAME { get; set; }
        public System.String MNAME { get; set; }
        public System.String LNAME { get; set; }
        public System.String IDNO { get; set; }
        public System.String RANK { get; set; }
        public System.String ORG { get; set; }
        public System.String LOCN { get; set; }
        public System.DateTime? DOMS { get; set; }
        public System.DateTime? DOP { get; set; }
        public System.String LOCNCODE { get; set; }
        public System.DateTime? DOB { get; set; }
    }

    [DbTable]
    public class MasterLookup
    {
        public System.String LU_Key { get; set; }
        public System.String LU_Group_Key { get; set; }
        public System.String User_Key { get; set; }
        public System.String LU_Description { get; set; }
        public System.String LU_ShortDesc { get; set; }
    }


    [DbTable]
    class PlanTable
    {
        public int ID { get; set; }
        public DateTime Date_Time { get; set; }
        public string ID_Plan { get; set; }
    }


    [DbTable("Person", schema: "dbo")]
    public class Person
    {
        [PrimaryKey]
        [DbIdentityColumn]
        [DbColumn("ID")]
        public int Id { get; set; }
        [DbColumn("AGE")]
        public int Age { get; set; }
        [DbColumn("FRST_NM")]
        public string FirstName { get; set; }
        [DbColumn("LAST_NM")]
        public string LastName { get; set; }
        [DbColumn("MID_INIT")]
        public string MiddleInitial { get; set; }
        [NavigationLink(NavigationType.ToSingleChild, nameof(Id), nameof(Feet.PersonId))]
        public Func<Feet> NavFeet { get; set; }
        [NavigationLink(NavigationType.ToChildren, nameof(Id), nameof(Shoes.PersonId))]
        public IQueryable<Shoes> NavShoes { get; set; }
    }

    [DbTable]
    public class Shoes
    {
        public int Id { get; set; }
        public int Age { get; set; }
        public string Style { get; set; }
        public int PersonId { get; set; }
        [NavigationLink(NavigationType.ToParent, nameof(Person.Id), nameof(PersonId))]
        public Person Person { get; set; }
    }

    [DbTable]
    public class Feet
    {
        public int Id { get; set; }
        public int Size { get; set; }
        public int PersonId { get; set; }
        [NavigationLink(NavigationType.ToParent, nameof(Person.Id), nameof(Id))]
        public Person Person { get; set; }
    }

    [DbTable]
    public class SiteExtension
    {
        public string SiteId { get; set; }
        public string AttributeType { get; set; }
        public string AttributeValue { get; set; }
    }

    [DbTable]
    public class SiteAuthorizationSetting
    {
        public Guid RowId { get; set; }
        public string SiteId { get; set; }
        public string ModuleName { get; set; }
        public string AuthorizationUserId { get; set; }
    }

    [Table("SLS_ORD")]
    [DbTable]
    public class SalesOrderWithSystemAnnotation
    {
        [Key]
        [Column("ROW_ID")]
        public Guid RowId { get; set; }
        [Column("ORD_ID")]
        public string SalesOrderId { get; set; }
        [Column("ORD_DT")]
        public DateTime? OrderDate { get; set; }
        [Column("CST_NM")]
        public string CustomerName { get; set; }
    }

    // we'll set the mapping for this entity from OnModelCreating
    public class SimulatedExternalEntity
    {
        public int PrimaryKey { get; set; }
        public string SomeOtherField { get; set; }
    }

    // The following three entities carry NO annotations; they are mapped entirely
    // through the fluent API in OnModelCreating (table/column names, keys,
    // navigations and a calculated property).
    public class FluentAuthor
    {
        public int Id { get; set; }
        public string FirstName { get; set; }
        public string LastName { get; set; }
        public int CountryId { get; set; }
        public IQueryable<FluentBook> Books { get; set; }
        public FluentBook PrimaryBook { get; set; }
        public FluentCountry Country { get; set; }
        // single related row sourced from a correlated subquery (OUTER APPLY)
        public FluentBook LatestBook { get; set; }
        public string FullName { get; set; }
    }

    public class FluentBook
    {
        public int Id { get; set; }
        public string Title { get; set; }
        public int AuthorId { get; set; }
        public int Year { get; set; }
        public FluentAuthor Author { get; set; }
    }

    public class FluentCountry
    {
        public int Id { get; set; }
        public string Name { get; set; }
    }

    // Composite-key pair mapped via the fluent key-selector API using `new { }` selectors.
    public class FluentCompany
    {
        public int CompanyId { get; set; }
        public int DivisionId { get; set; }
        public string Name { get; set; }
        public IQueryable<FluentEmployee> Employees { get; set; }
    }

    public class FluentEmployee
    {
        public int CompanyId { get; set; }
        public int DivisionId { get; set; }
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; }
        public FluentCompany Company { get; set; }
    }

    // Stands in for the record state a Record base class will carry, so that the exclusion mechanism
    // can be proven before that class exists.
    public enum CrudTestRecordState
    {
        Unchanged = 0,
        Added,
        Updated,
        Deleted,
    }

    // Every column kind and the required-field annotation, declared purely with attributes. This type
    // is deliberately NOT configured in OrmDbContext.OnModelCreating, so it also covers the on-demand
    // build path for an entity the model has never seen.
    [DbTable("CRUD_ANNOTATED_EMPLOYEE", schema: "dbo")]
    public class CrudAnnotatedEmployee
    {
        [PrimaryKey]
        [DbIdentityColumn]
        [DbColumn("EMP_ID")]
        public int EmployeeId { get; set; }

        [RequiredFieldValidation("First Name")]
        public string FirstName { get; set; }

        [RequiredFieldValidation]
        public string LastName { get; set; }

        public decimal Salary { get; set; }

        [DbInsertOnly]
        public string CreatedBy { get; set; }

        [DbUpdateOnly]
        public string ModifiedBy { get; set; }

        [DbReadOnlyColumn]
        public DateTime CreatedDate { get; set; }

        [DbRowVersion]
        public byte[] RowVer { get; set; }

        [DbNotMapped]
        public CrudTestRecordState RecordState { get; set; }
    }

    // The same ground covered fluently. LegacyId carries [DbIdentityColumn] so that the fluent call
    // overriding it can be observed.
    public class CrudFluentEmployee
    {
        public int EmployeeId { get; set; }
        public string Name { get; set; }
        public DateTime CreatedDate { get; set; }

        [DbIdentityColumn]
        public int LegacyId { get; set; }

        public byte[] RowVer { get; set; }

        // Excluded fluently via EntityBuilder<T>.Ignore rather than by annotation.
        public string ScratchNote { get; set; }
    }

    // A composite (value object) type embedded on an entity's own table. Deliberately reused on two
    // different entity properties below, each mapping to its own set of columns, to prove the mapping
    // is per-property rather than by naming convention.
    public class ZonedDateTimeValueObject
    {
        public string ZoneCode { get; set; }
        public DateTime LocalDateTime { get; set; }
        public DateTime ZuluDateTime { get; set; }
    }

    [DbTable("VALUE_OBJECT_ANNOTATED_ENTITY")]
    public class ValueObjectAnnotatedEntity
    {
        [PrimaryKey]
        public int Id { get; set; }

        [ValueObject(
            new[] { nameof(ZonedDateTimeValueObject.ZoneCode), nameof(ZonedDateTimeValueObject.LocalDateTime), nameof(ZonedDateTimeValueObject.ZuluDateTime) },
            new[] { "OUT_DT_TM_FROM", "OUT_DT_TM", "OUT_DT_TM_ZULU" })]
        public ZonedDateTimeValueObject ValObjOutTime { get; set; }

        [ValueObject(
            new[] { nameof(ZonedDateTimeValueObject.ZoneCode), nameof(ZonedDateTimeValueObject.LocalDateTime), nameof(ZonedDateTimeValueObject.ZuluDateTime) },
            new[] { "IN_DT_TM_TO", "IN_DT_TM", "IN_DT_TM_ZULU" })]
        public ZonedDateTimeValueObject ValObjInTime { get; set; }
    }

    // The same shape configured entirely through ModelBuilder / EntityBuilder<T>.ValueObject(...).
    public class ValueObjectFluentEntity
    {
        public int Id { get; set; }
        public ZonedDateTimeValueObject ValObjOutTime { get; set; }
        public ZonedDateTimeValueObject ValObjInTime { get; set; }
    }
}
