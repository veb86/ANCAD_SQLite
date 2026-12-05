# Пример модели освещения

1. Скопируйте `drawing-model.db` и откройте копию командой `DB_EDIT` или в
   `AcadDevices.DbEditor.Desktop.exe`.
2. Нажмите **Применить SQL-пресет…** и выберите `presets/01_Spec_Summary.sql`.
   Откройте `Spec_Summary`. В нём две позиции с количествами 1 и 5.
3. Нажмите **Экспорт в Excel по шаблону…** и выберите `spec-template.xlsx`.
   В готовой книге показаны исходный DWG, две позиции с формулами умножения
   и строка **Всего** со значением 6.
4. Примените два других пресета для просмотра кабеля с хендлами обеих точек
   подключения и двух устройств на щите ЩО-1.
5. Для импорта сделайте лист `Devices` с заголовками `Device_Id` и `Name`.
   Используйте GUID из таблицы `Devices` и измените имя. Выберите `Devices`
   слева, нажмите **Импорт из Excel…**, проверьте предпросмотр и подтвердите запись.

Пресеты используют следующие идентификаторы параметров из [schema.json](schema.json).

| Представление | Источник |
| --- | --- |
| `Spec_Summary` | `Repeat_Spec` с `Spec_Pos`, `Spec_Name`, `Spec_Count` |
| `Cable_Journal` | `Cables` с `Mark`, `Length`, `Start_Device_Id`, `End_Device_Id` и `AllEntities` для расшифровки GUID |
| `Panel_Groups` | `Panels.Name`, `Devices.Panel_Device_Id` и `AllEntities.SystemType` |

Чтобы пересоздать файлы примера, установите Python-пакет `xlsxwriter` и
выполните `python examples/generate_examples.py`.
