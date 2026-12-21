WITH l AS (
  SELECT a.TraceId AS Trace
  FROM separatedvalues.comma('./otel100k.csv', true, 0) a
  WHERE a.TraceId <> '' AND a.ServiceName = 'frontend'
    AND a.Body RLIKE r'(^|[^A-Za-z0-9İK])(?:[fF][aA][iIİ][lL][eE][dD])($|[^A-Za-z0-9İK])'
), r AS (
  SELECT b.TraceId AS Trace
  FROM separatedvalues.comma('./otel100k.csv', true, 0) b
  WHERE b.ServiceName = 'payment' AND b.TraceId <> ''
), hits AS (
  SELECT DISTINCT x.Trace AS Trace FROM l x JOIN r y ON x.Trace = y.Trace
)
SELECT COUNT(h.Trace) AS N FROM hits h;
