-- [Transfer] 저장된 이전 데이터를 문서(JSON) 하나로 돌려준다: { "data_key": [ 행, ... ], ... }   (SQL Server: dbo.uspTransferGetData)
--   다른 서버로 옮길 때 원본에서 이 문서를 받아 대상에서 usp_transfer_save_data 로 저장한다.   오류: CF002 잘못된 인자, CF003 데이터 없음
CREATE OR REPLACE FUNCTION usp_transfer_get_data(p_transfer_no bigint)
RETURNS TABLE (json_data json)
LANGUAGE plpgsql
AS $$
BEGIN
  IF p_transfer_no IS NULL THEN
    RAISE EXCEPTION 'p_transfer_no 가 필요합니다.' USING ERRCODE = 'CF002';
  END IF;
  IF NOT EXISTS (SELECT 1 FROM transfer_data AS d WHERE d.transfer_no = p_transfer_no) THEN
    RAISE EXCEPTION '저장된 이전 데이터가 없습니다: transfer_no %', p_transfer_no USING ERRCODE = 'CF003';
  END IF;

  RETURN QUERY SELECT ('{' || string_agg(to_json(d.data_key)::text || ':' || d.json_data, ',' ORDER BY d.seq_no) || '}')::json
               FROM transfer_data AS d WHERE d.transfer_no = p_transfer_no;
END;
$$;