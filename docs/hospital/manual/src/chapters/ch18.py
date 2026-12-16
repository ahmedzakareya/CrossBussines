ID = 'ch18'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الثامن عشر', 'CHAPTER EIGHTEEN', 'Chapter 18'
AR_TITLE, EN_TITLE = 'الحالة الثانية: أشعة الصدر وتقريرها', 'Case two: the chest X-ray and its report'
AR_TOC, EN_TOC = 'الحالة الثانية: أشعة الصدر', 'Case two: the chest X-ray'
AR_RUN, EN_RUN = 'الفصل الثامن عشر · أشعة الصدر', 'Chapter 18 · The chest X-ray'
AR_PATH = 'الطريق: <b>التشخيص ← الأشعة</b>، ثم الطلب من قائمة العمل، أو زر <b>الخطوة التالية</b> في بطاقة المريض'
EN_PATH = 'The way: <b>Diagnostics › Radiology</b>, then the order on the worklist, or the <b>Next step</b> button on the patient card'
AR = '''
  <p class="open"><span class="w">طلب</span> طبيب الباطنة مع التحليلين صورة أشعة للصدر، فوصلت إلى قائمة عمل الأشعة لحظة توقيع الزيارة. وفي القائمة تبويبات بحالة كل طلب: مجدول، وحضر، وقيد التصوير، وقيد كتابة التقرير، ومعتمد. وكان المريض قد حضر إلى الأشعة وصُوِّر، فطلبه الآن «قيد كتابة التقرير».</p>
  <p>يُفتح الطلب من صفّه. ثم تُرفق صورة الأشعة بزر الإرفاق في بطاقة <b>الصور</b>، بصيغة <span class="ltr">JPEG</span> أو <span class="ltr">PNG</span> أو <span class="ltr">DICOM</span>، ويسأل النظام قبل الإرفاق. وتُحفظ الصورة في مدير الملفات مربوطةً بطلب الأشعة، وتُفتح في عارض الصور المدمج: تكبير، وتحريك، وقياس، وضبط التباين.</p>
  <p>ثم يكتب أخصائي الأشعة التقرير: النتائج والخلاصة بالعربية والإنجليزية، ونوع النتيجة (طبيعي، أو غير طبيعي، أو حرج)، ويمكن أن يبدأ من قالب تقرير جاهز. ويُحفظ التقرير وهو يُكتب، ثم يُعتمد بزر <b>اعتماد التقرير</b> بعد سؤال. والاعتماد على مرحلتين: فني الأشعة يصوّر، والأخصائي يكتب ويعتمد. ولا يصل التقرير إلى الطبيب ولا إلى ملف المريض إلا بعد اعتماده. فإذا اعتُمد قُفل هو وصوره، فلا يُعدَّل بعد ذلك ولا تُزال صوره. وإذا كانت النتيجة حرجة، اختار الأخصائي الطبيب الذي يُبلَّغ بها فور الاعتماد.</p>
  <aside class="values"><h4>القيم المستعملة</h4><dl>
    <dt>الطلب</dt><dd>أشعة صدر <span class="ltr">RAD-000009</span> · المريض <span class="ltr">MRN-100033</span></dd>
    <dt>الصورة</dt><dd>صورة صدر أمامية خلفية مرسومة للاختبار</dd>
    <dt>النتائج</dt><dd>تظليل غير متجانس في المنطقة السفلية من الرئة اليمنى يطمس الحدّ الأيمن السفلي للقلب. لا انصباب جنبي. القلب بحجم طبيعي.</dd>
    <dt>الخلاصة</dt><dd>التهاب رئوي في الفص السفلي الأيمن · غير طبيعي</dd>
  </dl></aside>
  <figure><img src="img/46-case2-xray-worklist.png" alt=""><figcaption><span class="fn">الشكل 45</span>قائمة عمل الأشعة وتبويباتها، وطلب أشعة الصدر للمريض.</figcaption></figure>
  <figure><img src="img/47-case2-xray-signed.png" alt=""><figcaption><span class="fn">الشكل 46</span>التقرير بعد اعتماده: النتيجة غير طبيعية، والنتائج والخلاصة، ومن اعتمده، والصورة مقفلة معه، وسجل الفحص خطوة بخطوة.</figcaption></figure>
  <figure><img src="img/48-case2-xray-viewer.png" alt=""><figcaption><span class="fn">الشكل 47</span>صورة الصدر في عارض الصور المدمج، مع أدوات التباين والتحريك والتكبير والقياس.</figcaption></figure>
  <p>وبعد الاعتماد ينتقل المريض في رحلته إلى خطوة مراجعة النتائج مع الطبيب: فقد اكتملت نتائج المختبر والأشعة كلها.</p>
'''
EN = '''
  <p class="open"><span class="w">With</span> the two tests, the internal medicine doctor ordered a chest X-ray. It reached the radiology worklist the moment the visit was signed. The worklist has a tab for each state of an order: Scheduled, Arrived, Scanning, Reporting and Signed. The patient had already come to radiology and been scanned, so the order now waits in “Reporting”.</p>
  <p>The order opens from its row. The X-ray is attached with the attach button on the <b>Images</b> card, as a JPEG, PNG or DICOM file; the system asks before attaching. The picture is kept in the File Manager, attached to the imaging order, and opens in the built-in image viewer: zoom, move, measure and window/level.</p>
  <p>The radiologist then writes the report: the findings and the impression in Arabic and English, and the result (normal, abnormal or critical); a ready report template can be the starting point. The report is saved as it is written, then signed with <b>Sign report</b>, after a confirmation. Signing has two stages: the technologist scans, the radiologist writes and signs. The report reaches neither the doctor nor the patient file until it is signed. Once signed, it is locked with its images: it is no longer edited and its images are no longer removed. When the result is critical, the radiologist chooses the doctor to be told as soon as it is signed.</p>
  <aside class="values"><h4>The values used</h4><dl>
    <dt>The order</dt><dd>Chest X-ray RAD-000009 · patient MRN-100033</dd>
    <dt>The image</dt><dd>a drawn test chest PA radiograph</dd>
    <dt>Findings</dt><dd>Patchy consolidation in the right lower zone, blurring the lower right heart border. No pleural effusion. Normal heart size.</dd>
    <dt>Impression</dt><dd>Right lower lobe pneumonia · abnormal</dd>
  </dl></aside>
  <figure><img src="img/en/46-case2-xray-worklist.png" alt=""><figcaption><span class="fn">Figure 45.</span>The radiology worklist and its tabs, with the patient's chest X-ray order.</figcaption></figure>
  <figure><img src="img/en/47-case2-xray-signed.png" alt=""><figcaption><span class="fn">Figure 46.</span>The report once signed: the abnormal result, the findings and impression, who signed it, the image locked with it, and the exam log step by step.</figcaption></figure>
  <figure><img src="img/en/48-case2-xray-viewer.png" alt=""><figcaption><span class="fn">Figure 47.</span>The chest X-ray in the built-in image viewer, with its window/level, move, zoom and measure tools.</figcaption></figure>
  <p>Once signed, the patient's journey moves on to the results review with the doctor: every laboratory and radiology result is now in.</p>
'''
