BEGIN;

CREATE TABLE SelectedObjects AS
SELECT Handle, EntityType, DxfName, Layer, BlockName, Length, Area,
       MinX, MinY, MinZ, MaxX, MaxY, MaxZ, OriginX, OriginY, OriginZ,
       DirectionX, DirectionY, DirectionZ
FROM CAD_OBJECTS;

CREATE UNIQUE INDEX SelectedObjectsByHandle ON SelectedObjects(Handle);

CREATE VIEW SelectionByLayer AS
SELECT Layer, EntityType, count(*) AS ObjectCount
FROM SelectedObjects
GROUP BY Layer, EntityType;

CREATE VIEW XDataByApplication AS
SELECT Handle, Application, count(*) AS ValueCount
FROM CAD_XDATA
WHERE TypeCode <> 1001
GROUP BY Handle, Application;

COMMIT;

SELECT Layer, EntityType, ObjectCount FROM SelectionByLayer ORDER BY Layer, EntityType;
