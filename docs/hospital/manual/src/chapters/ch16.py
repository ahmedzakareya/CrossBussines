ID = 'ch16'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل السادس عشر', 'CHAPTER SIXTEEN', 'Chapter 16'
AR_TITLE, EN_TITLE = 'الحالة الثانية: عينتان لتحليلين', 'Case two: two samples for two tests'
AR_TOC, EN_TOC = 'الحالة الثانية: سحب العينات', 'Case two: collecting the samples'
AR_RUN, EN_RUN = 'الفصل السادس عشر · سحب العينات', 'Chapter 16 · The samples'
AR_PATH = 'الطريق: <b>التشخيص ← المختبر</b>، ثم الطلب، أو زر <b>الخطوة التالية</b> في بطاقة المريض'
EN_PATH = 'The way: <b>Diagnostics › Laboratory</b>, then the order, or the <b>Next step</b> button on the patient card'
AR = '''
  <p class="open"><span class="w">لكل</span> تحليل طلبه في المختبر، ولكل طلب أنبوبته وملصقها. فصورة الدم الكاملة تُسحب في أنبوبة، وبروتين سي التفاعلي في أنبوبة أخرى. ويُمسح في كل مرة سوار المريض ثم ملصق الأنبوبة، كما في الحالة الأولى. والسوار يحمل رقم ملف المريض، وملصق الأنبوبة يحمل رقم الطلب.</p>
  <aside class="values"><h4>ما يُمسح</h4><dl>
    <dt>صورة دم كاملة</dt><dd>السوار <span class="ltr">MRN-100033</span> · الملصق <span class="ltr">LAB-000023</span></dd>
    <dt>بروتين سي التفاعلي</dt><dd>السوار <span class="ltr">MRN-100033</span> · الملصق <span class="ltr">LAB-000024</span></dd>
  </dl></aside>
  <p>ويطابق النظام السوار بالمريض والملصق بالطلب. فإن وُضع ملصق أحد التحليلين على طلب الآخر، رُفض المسح وقيل تحت خانة الملصق إن الأنبوبة ليست لهذا الطلب. وكل مسح يُحفظ في سجل التحقق عند السرير، سواء طابق أو رُفض. وبعد السحب تصير حالة الطلب «سُحبت العينة»، وتصير خطوته التالية استلام العينة في المختبر.</p>
  <figure><img src="img/22-lab-collected.png" alt=""><figcaption><span class="fn">الشكل 21</span>طلب صورة الدم الكاملة بعد سحب العينة: سجل العينة، وزر الاستلام، والخطوة التالية في الأعلى.</figcaption></figure>
  <p>ثم تُستلم كل عينة في المختبر، وتُكتب نتائجها، وتُعتمد، كما في الحالة الأولى. والنتيجة الأعلى من المعدل الطبيعي تُكتب بالأحمر، وتُعلَّم بالحرف <span class="ltr">H</span>.</p>
  <aside class="values"><h4>النتائج</h4><dl>
    <dt>صورة دم كاملة</dt><dd><span class="ltr">WBC 15.8 H · RBC 4.92 · HGB 14.1 · HCT 42.5 · PLT 310 · NEUT 84 H</span></dd>
    <dt>بروتين سي التفاعلي</dt><dd><span class="ltr">CRP 96 H</span> (الطبيعي أقل من <span class="ltr">5</span>)</dd>
  </dl></aside>
  <figure><img src="img/23-lab-verified.png" alt=""><figcaption><span class="fn">الشكل 22</span>صورة الدم الكاملة بعد الاعتماد: كريات الدم البيضاء والعدلات مرتفعة، والخطوة التالية تحصيل المبلغ عند الشباك.</figcaption></figure>
  <h3>ترتيب الخطوات</h3>
  <p>يرتّب مسار المريض الخطوات كما يُعمل في العيادات الخارجية. أولًا الاستقبال قبل الخدمات: موافقة شركة التأمين على ما يحتاج موافقة، ثم تحصيل حصة المريض، لأن حصة المريض تُدفع قبل الخدمة. ثم المختبر والأشعة معًا: يظهران خطوتين متاحتين في الوقت نفسه، ويذهب المريض إلى أيهما شاء أولًا. فإذا اكتملت النتائج كلها عاد المريض إلى الطبيب الذي طلبها، في خطوة <b class="ui">مراجعة النتائج عند الطبيب</b>. ويسجّل الطبيب مراجعته بإضافة ملحق إلى الزيارة، ثم يقرر. وبعد ذلك الصيدلية، ثم إغلاق الفاتورة.</p>
'''
EN = '''
  <p class="open"><span class="w">Each</span> test has its own laboratory order, and each order its own tube and label. The complete blood count is drawn into one tube and the C-reactive protein into another. Each time, the patient's wristband is scanned and then the tube's label, as in case one. The wristband carries the patient's file number and the label carries the order number.</p>
  <aside class="values"><h4>What is scanned</h4><dl>
    <dt>Complete blood count</dt><dd>Wristband MRN-100033 · label LAB-000023</dd>
    <dt>C-reactive protein</dt><dd>Wristband MRN-100033 · label LAB-000024</dd>
  </dl></aside>
  <p>The system matches the wristband to the patient and the label to the order. If one test's label is scanned on the other's order, the scan is refused and the label field says the tube is not this order's. Every scan, matched or refused, is kept in the bedside check log. Once drawn, the order reads “Collected” and its next step is receiving the sample in the laboratory.</p>
  <figure><img src="img/en/22-lab-collected.png" alt=""><figcaption><span class="fn">Figure 21.</span>The complete blood count order once the sample is drawn: the sample log, the receive button, and the next step at the top.</figcaption></figure>
  <p>Each sample is then received in the laboratory, its results entered and verified, as in case one. A result above the normal range is shown in red and marked H.</p>
  <aside class="values"><h4>The results</h4><dl>
    <dt>Complete blood count</dt><dd>WBC 15.8 H · RBC 4.92 · HGB 14.1 · HCT 42.5 · PLT 310 · NEUT 84 H</dd>
    <dt>C-reactive protein</dt><dd>CRP 96 H (normal below 5)</dd>
  </dl></aside>
  <figure><img src="img/en/23-lab-verified.png" alt=""><figcaption><span class="fn">Figure 22.</span>The complete blood count once verified: white cells and neutrophils high, and the next step is the payment at the counter.</figcaption></figure>
  <h3>The order of the steps</h3>
  <p>The patient's journey orders the steps as outpatient clinics work. The desk comes first, before the services: the insurer's approval where one is needed, then the patient's share, which is due before the service. The laboratory and radiology come next, side by side: both are open at once, and the patient goes to either first. Once every result is in, the patient returns to the doctor who ordered them, in the step <b class="ui">Results review with the doctor</b>. The doctor records the review as an addendum to the visit, then decides. The pharmacy follows, then the bill is closed.</p>
'''
