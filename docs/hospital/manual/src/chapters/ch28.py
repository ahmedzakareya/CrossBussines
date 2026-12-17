ID = 'ch28'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل السابع والعشرون', 'CHAPTER TWENTY-SEVEN', 'Chapter 27'
AR_TITLE, EN_TITLE = 'الحالة الثالثة: الدواء من الصيدلية إلى الجناح', 'Case three: the medicine from the pharmacy to the ward'
AR_TOC, EN_TOC = AR_TITLE, EN_TITLE
AR_RUN, EN_RUN = 'الفصل السابع والعشرون · توجيه الأدوية', 'Chapter 27 · Medication routing'
AR_PATH = 'الطريق: <b>الصيدلية ← توجيه الأدوية</b>'
EN_PATH = 'The way: <b>Pharmacy › Medication routing</b>'
AR = '''
  <p class="open"><span class="w">كل</span> أمر دوائي يُتابَع في شاشة <b>توجيه الأدوية</b> عبر ست مراحل: الوصفة، ثم المراجعة، ثم التجهيز، ثم الإرسال، ثم الاستلام في الجناح، ثم الإعطاء. وكل مرحلة تُختم باسم من أدّاها ووقتها. وفي أسفل الشاشة <b>قواعد التوجيه</b>: الجرعة العاجلة STAT تُنقل مباشرة خلال خمس عشرة دقيقة، والدواء المخدّر يُنقل مع ناقل ويوقّع عليه شاهد عند الاستلام والإعطاء، والتجهيز يصرف من مستودع الصيدلية بالدفعة الأقرب انتهاءً (FEFO)، والاستلام في الجناح ينقل العهدة إلى التمريض. وفي هذا الفصل رحلة السيفترياكسون الذي كُتب للمريض في ليلته الأولى.</p>
  <h3>توجيه الدواء</h3>
  <p>يُضغط <b>توجيه دواء</b> فتُفتح نافذة «من الوصفة حتى سرير المريض». وفيها يُختار <b>الأمر الدوائي</b> من الأوامر السارية، ويظهر بصورة المريض واسمه وسريره والدواء. ثم <b>الأولوية</b>: روتيني، أو عاجل، أو STAT. ثم <b>طريقة الإعطاء</b>: الأنبوب الهوائي، أو ناقل، أو خزانة الجناح الآلية. ثم <b>الوحدات من المستودع</b>. واختيرت هنا الأولوية «عاجل» لأن المريض في إنتان، والإرسال بالأنبوب الهوائي، ووحدة واحدة هي فيال واحد بجرعة 1 جم. ثم ضُغط <b>إرسال</b>، فسأل النظام قبل الحفظ، وأُكّد، فظهرت للدواء رحلة رقمها MR-000010.</p>
  <figure><img src="img/100-case3-route-new.png" alt=""><figcaption><span class="fn">الشكل 77</span>توجيه دواء: الأمر الدوائي، والأولوية، وطريقة الإعطاء، والوحدات من المستودع.</figcaption></figure>
  <h3>المراجعة والتجهيز والإرسال</h3>
  <p>في جدول الرحلات أمام كل دواء: رقم الرحلة، والمريض، والدواء وطريقة إعطائه، والأولوية والطريق، ثم <b>التقدم</b> في ست دوائر، ثم <b>آخر خطوة</b> بصورة من أدّاها ووقتها، ثم زر المرحلة التالية. وعند الضغط على زر المرحلة تُفتح نافذة باسمها والدواء، وتسأل: «تسجيل هذه الخطوة باسمك والوقت الآن؟»، فلا يُحفظ شيء قبل <b>تأكيد</b>.</p>
  <figure><img src="img/101-case3-route-stamp.png" alt=""><figcaption><span class="fn">الشكل 78</span>نافذة المرحلة: ختم الخطوة باسم من أدّاها ووقتها بعد التأكيد.</figcaption></figure>
  <p>فراجع الصيدلي الأمر، ثم جهّزه، فصرف النظام فيالًا واحدًا من مستودع الصيدلية من الدفعة CEFT-2706، وهي الأقرب انتهاءً، وقيّد تكلفته. ثم أُرسل بالأنبوب الهوائي، فصارت الخطوة التالية <b>استلام</b> في الجناح. ويظهر الدواء في الجدول بعلامة <b>متأخر</b> إذا تجاوز الوقت المحدّد لأولويته.</p>
  <figure><img src="img/102-case3-route-table.png" alt=""><figcaption><span class="fn">الشكل 79</span>جدول الرحلات: رحلة السيفترياكسون MR-000010 بعد الإرسال، والخطوة التالية «استلام».</figcaption></figure>
  <h3>الاستلام في الجناح</h3>
  <p>ثم ضغطت الممرضة <b>استلام</b> وأكّدت، فانتقلت عهدة الدواء من الصيدلية إلى التمريض، وصارت الخطوة التالية <b>إعطاء</b>. ونافذة الإعطاء تطلب <b>مسح سوار المريض</b>، وتُسجَّل الجرعة في سجل إعطاء الأدوية. ولا تُعطى الجرعة المجدولة قبل موعدها بأكثر من ساعة، وجرعة السيفترياكسون موعدها الثامنة صباحًا. وإعطاء الجرعة موضوع فصل لاحق.</p>
  <p>وكُتب للمريض في الليلة نفسها أمر ثانٍ: باراسيتامول 1 جم بالفم <b>عند الحاجة</b>، للحمى فوق 38، ولا يزيد على 4 جم في اليوم. ووُجّه بالأولوية «روتيني» مع ناقل، ومرّ بالمراجعة والتجهيز من الدفعة PARA-2709 والإرسال حتى الاستلام في الجناح.</p>
  <aside class="values"><h4>القيم المستخدمة</h4><dl>
    <dt>الرحلة الأولى</dt><dd>MR-000010 · سيفترياكسون 1 جم وريدي · عاجل · الأنبوب الهوائي · وحدة واحدة · الدفعة CEFT-2706</dd>
    <dt>الرحلة الثانية</dt><dd>باراسيتامول 1 جم بالفم عند الحاجة · روتيني · ناقل · الدفعة PARA-2709</dd>
    <dt>المراحل المنجزة</dt><dd>المراجعة · التجهيز · الإرسال · الاستلام</dd>
  </dl></aside>
'''
EN = '''
  <p class="open"><span class="w">Every</span> medication order is followed on the <b>Medication routing</b> screen through six stages: prescribed, verified by the pharmacist, prepared, dispatched, received on the ward and administered. Each stage is stamped with who did it and when. At the foot of the screen are the <b>Routing rules</b>: a STAT dose goes straight by porter within fifteen minutes; a controlled drug goes by porter, and a witness signs when it is received and given; preparing takes the stock from the pharmacy store, nearest expiry first (FEFO); and receiving on the ward hands custody to nursing. This chapter follows the ceftriaxone written for the patient on their first night.</p>
  <h3>Sending a medication</h3>
  <p><b>Send a medication</b> is pressed and the window "From the prescription to the bedside" opens. The <b>Medication order</b> is chosen from the active orders and shows with the patient's photo, name, bed and the drug. Then the <b>Priority</b>: Routine, Urgent or STAT. Then the <b>Route</b>: Pneumatic tube, Porter or Ward automated cabinet. Then the <b>Units from the store</b>. Urgent was chosen here because the patient has sepsis, the pneumatic tube as the route, and one unit, a single 1 g vial. <b>Send</b> was pressed, the system asked before saving, the answer was confirmed, and the medicine's journey appeared as MR-000010.</p>
  <figure><img src="img/en/100-case3-route-new.png" alt=""><figcaption><span class="fn">Figure 77.</span>Sending a medication: the order, the priority, the route and the units from the store. (The Arabic screen.)</figcaption></figure>
  <h3>Verifying, preparing and dispatching</h3>
  <p>Each row of the journeys table shows the journey number, the patient, the drug and its route of administration, the priority and how it travels, then the <b>Progress</b> in six circles, then the <b>Last step</b> with the photo of whoever did it and the time, then the button for the next stage. Pressing that button opens a window with the stage's name and the drug, asking "Stamp this step with your name and the time?"; nothing is saved before <b>Confirm</b>.</p>
  <figure><img src="img/en/101-case3-route-stamp.png" alt=""><figcaption><span class="fn">Figure 78.</span>The stage window: the step is stamped with who did it and when, once confirmed. (The Arabic screen.)</figcaption></figure>
  <p>The pharmacist pressed <b>Verify</b>, then <b>Prepare</b>. The system took one vial from the pharmacy store from batch CEFT-2706, the nearest to expiry, and recorded its cost. It was then sent with <b>Dispatch</b> by pneumatic tube, and the next step became <b>Receive</b> on the ward. A medicine is marked <b>Late</b> in the table once it passes the time allowed for its priority.</p>
  <figure><img src="img/en/102-case3-route-table.png" alt=""><figcaption><span class="fn">Figure 79.</span>The journeys table: the ceftriaxone journey MR-000010 after dispatch, with "Receive" as the next step. (The Arabic screen.)</figcaption></figure>
  <h3>Receiving on the ward</h3>
  <p>The nurse then pressed <b>Receive</b> and confirmed, custody of the medicine passed from the pharmacy to nursing, and the next step became <b>Give</b>. The give window asks to <b>Scan the patient's wristband</b>, and the dose is recorded on the medication administration record. A scheduled dose cannot be given more than an hour before its time, and the ceftriaxone dose is due at eight in the morning. Giving the dose is the subject of a later chapter.</p>
  <p>A second order was written the same night: paracetamol 1 g by mouth <b>as needed</b>, for a fever above 38, no more than 4 g a day. It was sent as Routine by porter, and was verified, prepared from batch PARA-2709 and dispatched, up to its receipt on the ward.</p>
  <aside class="values"><h4>Values used</h4><dl>
    <dt>First journey</dt><dd>MR-000010 · ceftriaxone 1 g IV · Urgent · pneumatic tube · one unit · batch CEFT-2706</dd>
    <dt>Second journey</dt><dd>paracetamol 1 g by mouth as needed · Routine · porter · batch PARA-2709</dd>
    <dt>Stages done</dt><dd>verified · prepared · dispatched · received</dd>
  </dl></aside>
'''
