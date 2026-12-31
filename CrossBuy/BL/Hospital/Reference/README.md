# ICD-10-CM, fiscal year 2027

`icd10cm-2027.txt.gz`: 74,879 billable codes, one `code TAB English name` a line, codes without the point.

ICD-10-CM is published by the US National Center for Health Statistics (CDC) and CMS, and is in the public domain. In force
from 2026-10-01 to 2027-09-30. The rows were taken from the npm package `@lowlysre/icd-10-cm` 3.3.0 (MIT), which repackages
the official FY2027 file, because cdc.gov and cms.gov could not be reached on 2026-12-30. When they can, compare it with
the CMS file "2027 Code Descriptions in Tabular Order".

To move to a new edition: replace the file, change `HospitalIcd10List.Edition`, and clear `HospitalIcd10References`.
