WITH hits AS (
  SELECT DISTINCT a.TraceId AS Trace
  FROM separatedvalues.comma('./otel100k.csv', true, 0) a
  JOIN separatedvalues.comma('./otel100k.csv', true, 0) b
    ON a.TraceId = b.TraceId
  WHERE a.TraceId <> '' AND a.ServiceName = 'frontend'
    AND a.Body RLIKE r'(^|[^A-Za-z0-9İK])(?:[fF][aA][iIİ][lL][eE][dD])($|[^A-Za-z0-9İK])'
    AND b.ServiceName = 'payment'
)
SELECT COUNT(h.Trace) AS N FROM hits h;
