namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class ProductionQueryTests : TestBase
    {
        [TestMethod]
        public void Bench_stock_complex_query_test()
        {
            SqlAssert.Query(db =>
            {
                var benchStockRequisitionLines = db.CreateQuery<BenchStock_RequisitionLine>();
                var q = db.Source().From(() => new
                {
                br = QueryExtensions.Table<BenchStock_Requisition>(),
                tran_Site = QueryExtensions.Table<SiteBase>(),
                pid_CreatedBy = QueryExtensions.Table<MSTR_PID>(),
                pid_ProcessedBy = QueryExtensions.Table<MSTR_PID>(),
                mlu_tran_Site_City = QueryExtensions.Table<MasterLookup>()
                })
                .LeftJoin(x => x.tran_Site, x => x.br.Trans_DODAAC == x.tran_Site.LOCNCODE)
                .LeftJoin(x => x.pid_CreatedBy, x => x.br.CreatedByPID == x.pid_CreatedBy.PID)
                .LeftJoin(x => x.pid_ProcessedBy, x => x.br.IssuedByPID == x.pid_ProcessedBy.PID)
                .LeftJoin(x => x.mlu_tran_Site_City, x => x.tran_Site.CITY == x.mlu_tran_Site_City.User_Key && "LOCN" == x.mlu_tran_Site_City.LU_Group_Key)
                .LeftJoin(benchStockRequisitionLines
                .GroupBy(y => y.BenchStockDocNum)
                .Select(y => new { DocNum = y.Key, LinesRequested = y.Sum(z => z.QtyRequested), LinesIssued = y.Sum(z => z.QtyIssued) }),
                (src, jt) => new { src.br, src.tran_Site, src.pid_CreatedBy, src.pid_ProcessedBy, src.mlu_tran_Site_City, bl = jt },
                x => x.br.DOC_NUM == x.bl.DocNum
                )
                ;
                var finalQuery = q.Select(x => new
                {
                DOC_NUM = x.br.DOC_NUM,
                Trans_DODAAC = x.br.Trans_DODAAC,
                Req_PID = x.br.Req_PID,
                Req_Julian = x.br.Req_Julian,
                Req_Seq = x.br.Req_Seq,
                DocNumDisplay = x.br.DocNumDisplay,
                Status = x.br.Status,
                SubmittedOn = x.br.SubmittedOn,
                SubmittedBy = x.br.SubmittedBy,
                SubmittedByPID = x.br.SubmittedByPID,
                IssuedOn = x.br.IssuedOn,
                IssuedBy = x.br.IssuedBy,
                IssuedByPID = x.br.IssuedByPID,
                Remarks = x.br.Remarks,
                CreatedByPID = x.br.CreatedByPID,
                UpdatedByPID = x.br.UpdatedByPID,
                UIC_Desc = x.tran_Site.LOCNDSCR,
                UIC_City = x.tran_Site.CITY,
                UIC_City_Desc = x.mlu_tran_Site_City.LU_ShortDesc,
                CreatedByPID_Rank = x.pid_CreatedBy.RANK,
                ProcessedByPID_Rank = x.pid_ProcessedBy.RANK,
                LinesRequested = x.bl.LinesRequested,
                LinesIssued = x.bl.LinesIssued,
                LinesOutOfStock = x.br.IssuedOn != null ? x.bl.LinesRequested - x.bl.LinesIssued : null
                });
                return finalQuery;
            },
                @"
SELECT t1.DOC_NUM AS DOC_NUM, t1.Trans_DODAAC AS Trans_DODAAC, t1.Req_PID AS Req_PID, t1.Req_Julian AS Req_Julian, t1.Req_Seq AS Req_Seq, t1.DocNumDisplay AS DocNumDisplay, t1.Status AS Status, t1.SubmittedOn AS SubmittedOn, t1.SubmittedBy AS SubmittedBy, t1.SubmittedByPID AS SubmittedByPID, t1.IssuedOn AS IssuedOn, t1.IssuedBy AS IssuedBy, t1.IssuedByPID AS IssuedByPID, t1.Remarks AS Remarks, t1.CreatedByPID AS CreatedByPID, t1.UpdatedByPID AS UpdatedByPID, t2.LOCNDSCR AS UIC_Desc, t2.CITY AS UIC_City, t3.LU_ShortDesc AS UIC_City_Desc, t4.RANK AS CreatedByPID_Rank, t5.RANK AS ProcessedByPID_Rank, t6.LinesRequested AS LinesRequested, t6.LinesIssued AS LinesIssued, CASE WHEN (t1.IssuedOn IS NOT NULL) THEN (t6.LinesRequested - t6.LinesIssued) ELSE @p0 END AS LinesOutOfStock
FROM BenchStock_Requisition AS t1
LEFT JOIN SiteBase AS t2 ON (t1.Trans_DODAAC = t2.LOCNCODE)
LEFT JOIN MSTR_PID AS t4 ON (t1.CreatedByPID = t4.PID)
LEFT JOIN MSTR_PID AS t5 ON (t1.IssuedByPID = t5.PID)
LEFT JOIN MasterLookup AS t3 ON ((t2.CITY = t3.User_Key) AND (@p1 = t3.LU_Group_Key))
LEFT JOIN (
SELECT t7.BenchStockDocNum AS DocNum, Sum(t7.QtyRequested) AS LinesRequested, Sum(t7.QtyIssued) AS LinesIssued
FROM BenchStock_RequisitionLine AS t7
GROUP BY t7.BenchStockDocNum
) AS t6 ON (t1.DOC_NUM = t6.DocNum)");
        }


        [TestMethod()]
        public void Plan_table_complex_query()
        {
            SqlAssert.Query(db =>
            {
                var planTable = db.CreateQuery<PlanTable>();
                var q = planTable
                .Select(
                x => new
                {
                x.ID,
                x.Date_Time,
                x.ID_Plan,
                ID_Plan_Adv_Start = x.ID_Plan ?? planTable.Where(y => y.ID < x.ID && y.ID_Plan != null).Max(y => y.ID).ToString()
                }
                )
                .GroupBy(x => x.ID_Plan_Adv_Start)
                .Select(x => new
                {
                Start_Date = x.Min(y => y.Date_Time),
                End_Date = x.Max(y => y.Date_Time),
                Plan_ID = x.Min(y => y.ID_Plan),
                Count_PlanID = x.Count()
                }
                )
                .OrderBy(x => x.Start_Date)
                ;
                return q;
            },
                @"
SELECT Min(t1.Date_Time) AS Start_Date, Max(t1.Date_Time) AS End_Date, Min(t1.ID_Plan) AS Plan_ID, Count(1) AS Count_PlanID
FROM (
SELECT t2.ID AS ID, t2.Date_Time AS Date_Time, t2.ID_Plan AS ID_Plan, COALESCE(t2.ID_Plan, CAST((
SELECT Max(t3.ID) AS Col1
FROM PlanTable AS t3
WHERE ((t3.ID < t2.ID) AND (t3.ID_Plan IS NOT NULL))
) AS NonUnicodeString(MAX))) AS ID_Plan_Adv_Start
FROM PlanTable AS t2
) AS t1
GROUP BY t1.ID_Plan_Adv_Start
ORDER BY Start_Date ASC");
        }

    }
}
